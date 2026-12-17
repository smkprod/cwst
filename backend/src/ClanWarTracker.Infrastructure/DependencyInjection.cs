using ClanWarTracker.Application.Security;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.ClashRoyale;
using ClanWarTracker.Infrastructure.Persistence;
using ClanWarTracker.Infrastructure.Persistence.Repositories;
using ClanWarTracker.Infrastructure.Telegram;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot;

namespace ClanWarTracker.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        // БД: на хостинге (Render) — PostgreSQL через env DATABASE_URL,
        // локально — SQLite из ConnectionStrings:Default
        // Trim: хвостовой пробел/перенос строки при вставке в Render ломает строку подключения
        var databaseUrl = config["DATABASE_URL"]?.Trim();
        if (!string.IsNullOrEmpty(databaseUrl))
        {
            services.AddDbContext<AppDbContext>(o =>
                o.UseNpgsql(ConvertPostgresUrl(databaseUrl)));
        }
        else
        {
            services.AddDbContext<AppDbContext>(o =>
                o.UseSqlite(config.GetConnectionString("Default") ?? "Data Source=clanwar.db"));
        }

        // SizeLimit ограничивает кэш: ключи содержат теги от пользователя (war:{tag},
        // playerinfo:{tag}…), поэтому без лимита поток запросов с разными тегами раздувает
        // память до OOM. Size записи - примерный вес в КБ (мелочь - 1, профиль - 50, журнал
        // боёв - 150, журнал войн клана - 300, картинка - её размер), так что лимит - это
        // бюджет около 60 МБ на процесс, а не число записей: раньше 20k записей по 200 КБ
        // «помещались» в лимит и занимали гигабайты.
        services.AddMemoryCache(o => o.SizeLimit = 60_000);

        // Токены: сперва плоские env-переменные (хостинг), затем appsettings (локально).
        // CleanToken убирает переносы строк/пробелы — длинные ключи часто вставляют с разрывами,
        // а заголовок Authorization падает с FormatException на любом \n.
        var crToken = CleanToken(config["CLASH_ROYALE_API_TOKEN"]) ?? CleanToken(config["ClashRoyale:ApiToken"]);
        var botToken = CleanToken(config["TELEGRAM_BOT_TOKEN"]) ?? CleanToken(config["Telegram:BotToken"]);

        // База CR API настраивается: на хостинге с плавающим IP (Render free) используем
        // прокси RoyaleAPI (https://proxy.royaleapi.dev/v1/) — в ключе тогда один IP 45.79.218.79.
        var crBaseUrl = config["CLASH_ROYALE_API_BASE_URL"]?.Trim();
        if (string.IsNullOrEmpty(crBaseUrl)) crBaseUrl = "https://api.clashroyale.com/v1/";
        if (!crBaseUrl.EndsWith('/')) crBaseUrl += "/";

        // Таймаут обязателен: по умолчанию HttpClient ждёт 100 секунд, и подвисший
        // CR API держал бы наш запрос всё это время — Mini App успевал показать ошибку.
        // 12 секунд с запасом хватает живому API и быстро отсекает мёртвый.
        services.AddHttpClient<IClashRoyaleApi, ClashRoyaleApiClient>(http =>
        {
            http.BaseAddress = new Uri(crBaseUrl);
            http.Timeout = TimeSpan.FromSeconds(12);
            http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", crToken);
        })
        .AddHttpMessageHandler(() => new TransientRetryHandler());

        services.AddSingleton<ITelegramBotClient>(new TelegramBotClient(botToken!));

        services.AddScoped<INotificationSender, TelegramNotificationSender>();

        // Telegram-виджеты (Bot API 10.4): выключены, пока не задан TELEGRAM_WIDGETS=1
        services.AddHttpClient(TelegramWidgetSender.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(15));
        var widgetsOn = config["TELEGRAM_WIDGETS"]?.Trim() is "1" or "true" or "True";
        services.AddSingleton<IWidgetSender>(sp => new TelegramWidgetSender(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TelegramWidgetSender>>(),
            botToken, widgetsOn, config["TELEGRAM_WIDGET_API"],
            config["TELEGRAM_WIDGET_TEST_ENV"]?.Trim() is "1" or "true"));
        services.AddScoped<IChannelPublisher, TelegramChannelPublisher>();

        // Новости для канала: чтение лент и (по ключу в .env) пересказ по-русски
        services.AddHttpClient<INewsFeedReader, ClanWarTracker.Infrastructure.News.FeedReader>(http =>
            http.Timeout = TimeSpan.FromSeconds(20));
        // Кто пишет посты из новостей: DeepSeek, если задан его ключ, иначе Claude. Оба
        // необязательны - без ключей новость оформляется без пересказа.
        var deepseekKey = CleanToken(config["DEEPSEEK_API_KEY"]);
        var deepseekModel = config["DEEPSEEK_MODEL"]?.Trim() is { Length: > 0 } dm ? dm : "deepseek-chat";
        var anthropicKey = CleanToken(config["ANTHROPIC_API_KEY"]);
        var anthropicModel = config["ANTHROPIC_MODEL"]?.Trim();
        services.AddHttpClient("newsai", http => http.Timeout = TimeSpan.FromSeconds(90));
        services.AddScoped<INewsTranslator>(sp =>
        {
            var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient("newsai");
            return !string.IsNullOrEmpty(deepseekKey)
                ? new ClanWarTracker.Infrastructure.News.OpenAiCompatibleNewsTranslator(
                    http, "DeepSeek", "https://api.deepseek.com", deepseekKey, deepseekModel)
                : new ClanWarTracker.Infrastructure.News.AnthropicNewsTranslator(http, anthropicKey, anthropicModel);
        });
        // Банка Монобанка: ключ личного API в .env. Без него оплата через банку
        // подтверждается руками в панели.
        var monoToken = CleanToken(config["MONOBANK_TOKEN"]);
        services.AddHttpClient("monobank", http =>
        {
            http.BaseAddress = new Uri("https://api.monobank.ua/");
            http.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddScoped<IMonobankClient>(sp => new ClanWarTracker.Infrastructure.Monobank.MonobankClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("monobank"), monoToken));
        services.AddSingleton<ClanWarTracker.Application.Notifications.ICardUrls>(
            new CardUrls(config["PUBLIC_BASE_URL"]?.Trim().TrimEnd('/'), botToken));
        services.AddScoped<IClanRepository, ClanRepository>();
        services.AddScoped<IPlayerRepository, PlayerRepository>();
        services.AddScoped<IWarSnapshotRepository, WarSnapshotRepository>();
        services.AddScoped<IRecruitmentRepository, RecruitmentRepository>();
        services.AddScoped<ITournamentRepository, TournamentRepository>();
        services.AddScoped<IGameTournamentRepository, GameTournamentRepository>();
        services.AddScoped<IWarBattleRepository, WarBattleRepository>();
        services.AddScoped<IRespectRepository, RespectRepository>();
        services.AddScoped<IActivityRepository, ActivityRepository>();
        services.AddScoped<IAdventRepository, AdventRepository>();
        services.AddScoped<IClanFunRepository, ClanFunRepository>();
        services.AddScoped<IClanChallengeRepository, ClanChallengeRepository>();
        services.AddScoped<IPlayerAccountRepository, PlayerAccountRepository>();
        services.AddScoped<IScheduledBroadcastRepository, ScheduledBroadcastRepository>();
        services.AddScoped<IAppOpenRepository, AppOpenRepository>();
        services.AddScoped<IFunnelRepository, FunnelRepository>();
        services.AddScoped<IFeedbackRepository, FeedbackRepository>();
        services.AddScoped<IRaceTickRepository, RaceTickRepository>();
        services.AddScoped<IQuestRepository, QuestRepository>();
        services.AddScoped<IWarWidgetRepository, WarWidgetRepository>();
        services.AddScoped<IJarRepository, JarRepository>();
        services.AddScoped<IRaceLogRepository, RaceLogRepository>();
        services.AddScoped<ITopPlayerRepository, TopPlayerRepository>();
        services.AddScoped<IMetaRepository, MetaRepository>();
        services.AddScoped<IChallengeRepository, ChallengeRepository>();
        services.AddScoped<IDuelRepository, DuelRepository>();
        services.AddScoped<ICreatorChallengeRepository, CreatorChallengeRepository>();
        services.AddScoped<IChannelPostRepository, ChannelPostRepository>();
        services.AddScoped<IPlayerBattleRepository, PlayerBattleRepository>();
        services.AddScoped<IEntitlementRepository, EntitlementRepository>();
        services.AddScoped<IPlayerAlertPrefsRepository, PlayerAlertPrefsRepository>();
        services.AddScoped<ITiltAlertRepository, TiltAlertRepository>();
        services.AddScoped<IServiceModeratorRepository, ServiceModeratorRepository>();
        services.AddScoped<IServiceSettingRepository, ServiceSettingRepository>();
        services.AddScoped<IClanMessageRepository, ClanMessageRepository>();
        services.AddScoped<ISponsorPaymentRepository, SponsorPaymentRepository>();
        services.AddScoped<IAcquisitionRepository, AcquisitionRepository>();
        services.AddScoped<ICampaignRepository, CampaignRepository>();

        // Права на сервис — здесь, а не в Program.cs каждого хоста: иначе API и воркер
        // разъехались бы в понимании того, кто владелец, и разошлись бы молча.
        services.AddSingleton(new ServiceAccessOptions(
            long.TryParse(config["Owner:TelegramUserId"], out var ownerId) ? ownerId : 0));
        services.AddScoped<ServiceAccess>();
        // Ключ подписи пропусков к картинкам-загадкам — тот же токен бота. Отдельный
        // секрет пришлось бы заводить в .env на сервере, куда доступа нет ни у кого,
        // кроме владельца, а выигрыш нулевой: утечка любого из них одинаково фатальна.
        services.AddScoped<ISentNotificationRepository, SentNotificationRepository>();

        return services;
    }

    /// <summary>
    /// Создаёт/обновляет схему БД при старте. SQLite — через миграции;
    /// PostgreSQL — EnsureCreated (миграции в репо сгенерированы под SQLite).
    /// Ретраи: на хостинге БД может подниматься позже сервиса.
    /// </summary>
    public static async Task InitDatabaseAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (db.Database.IsNpgsql())
                {
                    await db.Database.EnsureCreatedAsync();
                    // EnsureCreated не добавляет колонки в уже существующие таблицы.
                    // Идемпотентно дотягиваем схему до текущей модели (для Postgres миграций нет).
                    await EnsureNpgsqlColumnsAsync(db);
                }
                else
                {
                    await db.Database.MigrateAsync();
                }

                await MergeDuplicatePlayersAsync(db);
                return;
            }
            catch when (attempt < 5)
            {
                await Task.Delay(TimeSpan.FromSeconds(3 * attempt));
            }
        }
    }

    /// <summary>
    /// Схлопывает дубли игроков: один и тот же тег в одном клане мог получить две записи —
    /// заготовку от лидера (/bind, только @username) и собственную привязку игрока (/link).
    /// В панели такой человек висел дважды, и в общем счёте игроков тоже считался дважды.
    ///
    /// Причину устранили в LinkPlayerUseCase, но уже созданные пары надо свести. Правило
    /// осторожное: сливаем, только когда Telegram-аккаунт стоит максимум за одной записью.
    /// Если аккаунтов два — это разные люди на один тег, и решать за них мы не вправе.
    /// </summary>
    /// <summary>
    /// Переносит спонсорство, попавшее не в ту строку игрока, на его настоящую строку.
    ///
    /// Тег не уникален: у игрока по строке на каждый клан, где он бывал, а выдача
    /// искала по тегу без порядка и брала любую. Оплата звёздами и ручная выдача из
    /// панели могли записать срок в старую строку из чужого клана, которую
    /// приложение не читает, — звёзды списаны, звезды у игрока нет.
    ///
    /// Настоящая строка - та, к которой привязан Telegram самого человека. Если таких
    /// строк у тега несколько или нет ни одной, не трогаем: однозначного владельца нет.
    /// Оставшиеся дни чужих строк ДОБАВЛЯЮТСЯ к его сроку, а не сравниваются с ним:
    /// каждая такая выдача была продлением для этого человека, и максимум съел бы
    /// оплаченное, если у него уже шло своё спонсорство.
    ///
    /// Запускается только воркером. API стартует одновременно с ним, и два прохода
    /// параллельно прибавили бы одни и те же дни дважды. Повторный запуск безопасен:
    /// чужие строки после переноса очищены, и переносить второй раз нечего.
    /// </summary>
    /// <returns>Что перенесено - по строке на игрока, для лога вызывающего.</returns>
    public static async Task<List<string>> RepairMisplacedSponsorshipAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = new List<string>();
        var now = DateTime.UtcNow;
        var sponsoredTags = await db.Players
            .Where(p => p.SponsorUntilUtc != null && p.SponsorUntilUtc > now && p.TelegramUserId == null)
            .Select(p => p.PlayerTag.ToUpper())
            .Distinct()
            .ToListAsync();
        if (sponsoredTags.Count == 0) return report;

        foreach (var tag in sponsoredTags)
        {
            var rows = await db.Players.Where(p => p.PlayerTag.ToUpper() == tag).ToListAsync();
            var claimed = rows.Where(r => r.TelegramUserId != null).ToList();
            if (claimed.Count != 1) continue;

            var owner = claimed[0];
            var strays = rows
                .Where(r => r.Id != owner.Id && r.SponsorUntilUtc is { } u && u > now)
                .ToList();
            if (strays.Count == 0) continue;

            var extra = strays.Aggregate(TimeSpan.Zero, (acc, r) => acc + (r.SponsorUntilUtc!.Value - now));
            var from = owner.SponsorUntilUtc is { } until && until > now ? until : now;
            owner.SponsorUntilUtc = from + extra;
            owner.SponsorBackgroundKey ??= strays.Select(r => r.SponsorBackgroundKey).FirstOrDefault(k => k != null);
            owner.SponsorClanBackgroundKey ??= strays.Select(r => r.SponsorClanBackgroundKey).FirstOrDefault(k => k != null);

            foreach (var r in strays)
            {
                r.SponsorUntilUtc = null;
                r.SponsorBackgroundKey = null;
                r.SponsorClanBackgroundKey = null;
            }
            report.Add($"{owner.PlayerTag} -> row {owner.Id} from {strays.Count} stray row(s), until {owner.SponsorUntilUtc:u}");
        }

        if (report.Count > 0) await db.SaveChangesAsync();
        return report;
    }

    private static async Task MergeDuplicatePlayersAsync(AppDbContext db)
    {
        try
        {
            var groups = await db.Players
                .GroupBy(p => new { p.ClanId, p.PlayerTag })
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToListAsync();

            if (groups.Count == 0) return;

            var removed = 0;
            foreach (var key in groups)
            {
                var rows = await db.Players
                    .Where(p => p.ClanId == key.ClanId && p.PlayerTag == key.PlayerTag)
                    .OrderBy(p => p.Id)
                    .ToListAsync();

                var claimed = rows.Where(r => r.TelegramUserId is not null).ToList();
                if (claimed.Count > 1) continue;   // два разных аккаунта на тег — не наше дело

                // Выживает подтверждённая привязка, а если её нет — самая ранняя запись
                var keep = claimed.FirstOrDefault() ?? rows[0];

                foreach (var dup in rows.Where(r => r.Id != keep.Id))
                {
                    // Юзернейм из заготовки лидера может оказаться единственным, что у нас есть
                    if (string.IsNullOrEmpty(keep.TelegramUsername) && !string.IsNullOrEmpty(dup.TelegramUsername))
                        keep.TelegramUsername = dup.TelegramUsername;
                    keep.CreatedAtUtc ??= dup.CreatedAtUtc;

                    db.Players.Remove(dup);
                    removed++;
                }
            }

            if (removed > 0) await db.SaveChangesAsync();
        }
        catch
        {
            // Чистка — вспомогательная работа. Уронить из-за неё запуск сервиса нельзя:
            // дубль в списке неприятен, недоступный бот куда хуже.
        }
    }

    /// <summary>
    /// Идемпотентно добавляет недостающие колонки в существующую PostgreSQL-схему.
    /// Нужно потому, что для Postgres схема создаётся через EnsureCreated (без миграций),
    /// а он не умеет дотягивать новые поля в уже созданные таблицы.
    /// Каждая новая колонка модели — одна строка ADD COLUMN IF NOT EXISTS здесь.
    /// </summary>
    private static async Task EnsureNpgsqlColumnsAsync(AppDbContext db)
    {
        // Уникальный индекс по чату должен быть ЧАСТИЧНЫМ: ноль означает «чат не
        // привязан», и таких кланов много. Бот заводит клан сам, когда игрок
        // присылает тег в личку, и со сплошным индексом второй такой клан падал
        // с duplicate key — а ошибка базы улетала игроку в ответ.
        //
        // EnsureCreated существующий индекс не переделывает, поэтому пересоздаём
        // руками и только если он ещё сплошной: наличие WHERE в определении и есть
        // признак того, что чинить уже нечего.
        await db.Database.ExecuteSqlRawAsync(@"
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_indexes
        WHERE indexname = 'IX_Clans_TelegramChatId' AND indexdef LIKE '%WHERE%'
    ) THEN
        DROP INDEX IF EXISTS ""IX_Clans_TelegramChatId"";
        CREATE UNIQUE INDEX ""IX_Clans_TelegramChatId""
            ON ""Clans"" (""TelegramChatId"") WHERE ""TelegramChatId"" <> 0;
    END IF;
END $$;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"PlanReminderStageSent\" integer NOT NULL DEFAULT 0;");

        // Тема (Topic) форума группы, куда слать напоминания/отчёты — если /setup был выполнен внутри темы.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"TelegramMessageThreadId\" integer;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"PingThreadId\" integer;");
        // Аватар игрока: персонаж из набора, виден в составе и на картинках бота
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"AvatarKey\" text;");
        // Развлечения клана: колесо удачи и награды от главы
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ClanFunEvents"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanId"" integer NOT NULL,
    ""Type"" text NOT NULL,
    ""PlayerTag"" text NOT NULL,
    ""PlayerName"" text NOT NULL,
    ""Kind"" text NOT NULL,
    ""Note"" text,
    ""ByName"" text NOT NULL,
    ""ByTelegramUserId"" bigint NOT NULL,
    ""CreatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_ClanFunEvents_ClanId_CreatedUtc\" ON \"ClanFunEvents\" (\"ClanId\", \"CreatedUtc\");");
        // Челленджи внутри клана от главы
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ClanChallenges"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanId"" integer NOT NULL,
    ""Type"" text NOT NULL,
    ""Goal"" integer NOT NULL,
    ""Prize"" text,
    ""ByName"" text NOT NULL,
    ""ByTelegramUserId"" bigint NOT NULL,
    ""SeasonId"" integer NOT NULL,
    ""SectionIndex"" integer NOT NULL,
    ""StartUtc"" timestamptz NOT NULL,
    ""EndUtc"" timestamptz NOT NULL,
    ""BaselineJson"" text NOT NULL,
    ""ProgressJson"" text NOT NULL,
    ""Status"" text NOT NULL,
    ""FinishedUtc"" timestamptz
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_ClanChallenges_ClanId\" ON \"ClanChallenges\" (\"ClanId\");");
        // Твинки: сохранённые аккаунты человека
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""PlayerAccounts"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" text NOT NULL,
    ""Name"" text NOT NULL,
    ""AddedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_PlayerAccounts_TelegramUserId_PlayerTag\" ON \"PlayerAccounts\" (\"TelegramUserId\", \"PlayerTag\");");
        // Отложенные рассылки владельца
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ScheduledBroadcasts"" (
    ""Id"" serial PRIMARY KEY,
    ""Text"" text NOT NULL,
    ""ToDm"" boolean NOT NULL,
    ""ToChats"" boolean NOT NULL,
    ""PhotoIdsJson"" text,
    ""SendAtUtc"" timestamptz NOT NULL,
    ""CreatedByTelegramUserId"" bigint NOT NULL,
    ""CreatedUtc"" timestamptz NOT NULL,
    ""Status"" text NOT NULL,
    ""SentDm"" integer NOT NULL DEFAULT 0,
    ""SentChats"" integer NOT NULL DEFAULT 0,
    ""FailedDm"" integer NOT NULL DEFAULT 0,
    ""FailedChats"" integer NOT NULL DEFAULT 0,
    ""SentUtc"" timestamptz
);");
        // Новогодний календарь: кто какие окошки открыл
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""AdventOpens"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""Day"" integer NOT NULL,
    ""OpenedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_AdventOpens_TelegramUserId_Day\" ON \"AdventOpens\" (\"TelegramUserId\", \"Day\");");

        // Гибкие настройки уведомлений (вкл/выкл + канал по каждому типу) в JSON.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"NotificationSettingsJson\" text;");

        // Дедуп анонса начала КВ (чтобы не повторялся при деплое/рестарте воркера).
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"LastWarStartKey\" text;");

        // Журнал отправленных уведомлений: дедуп пережил бы рестарт воркера.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""SentNotifications"" (
    ""Id"" serial PRIMARY KEY,
    ""Kind"" varchar(32) NOT NULL,
    ""Key"" varchar(200) NOT NULL,
    ""SentAtUtc"" timestamptz NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SentNotifications_Kind_Key\" ON \"SentNotifications\" (\"Kind\", \"Key\");");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_SentNotifications_SentAtUtc\" ON \"SentNotifications\" (\"SentAtUtc\");");

        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""RecruitmentProfiles"" (
    ""Id"" serial PRIMARY KEY,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""TelegramUserId"" bigint NOT NULL,
    ""Name"" varchar(64) NOT NULL,
    ""Note"" varchar(500),
    ""IsActive"" boolean NOT NULL DEFAULT true,
    ""CreatedAtUtc"" timestamptz NOT NULL,
    ""UpdatedAtUtc"" timestamptz NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_RecruitmentProfiles_PlayerTag\" ON \"RecruitmentProfiles\" (\"PlayerTag\");");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_RecruitmentProfiles_TelegramUserId\" ON \"RecruitmentProfiles\" (\"TelegramUserId\");");

        // Игроки без клана: ClanId теперь nullable
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ALTER COLUMN \"ClanId\" DROP NOT NULL;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"LastSmartAlertSentAt\" timestamptz;");

        // Реферальная атрибуция: кто пригласил игрока (добавлено после первого релиза).
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"ReferrerTelegramUserId\" bigint;");

        // Снимок уровней наград: по нему ловим момент «открыл новую ачивку».
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"SeenAchievementsJson\" text;");

        // @username игрока в Telegram — для тегов по юзернейму в чате.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"TelegramUsername\" text;");

        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Tournaments"" (
    ""Id"" serial PRIMARY KEY,
    ""Name"" varchar(80) NOT NULL,
    ""Description"" varchar(2000),
    ""PrizeInfo"" varchar(500),
    ""ClanInviteLink"" varchar(300) NOT NULL,
    ""CreatorTelegramUserId"" bigint NOT NULL,
    ""CreatorPlayerTag"" varchar(16) NOT NULL,
    ""CreatorName"" varchar(64) NOT NULL,
    ""BestOf"" integer NOT NULL DEFAULT 1,
    ""MaxParticipants"" integer NOT NULL DEFAULT 16,
    ""Status"" integer NOT NULL DEFAULT 0,
    ""CreatedAtUtc"" timestamptz NOT NULL,
    ""BracketGeneratedAtUtc"" timestamptz,
    ""CompletedAtUtc"" timestamptz
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Tournaments_CreatorTelegramUserId\" ON \"Tournaments\" (\"CreatorTelegramUserId\");");

        // Колонки, добавленные после первого релиза турниров (CREATE TABLE выше не дотягивает их
        // в уже существующую таблицу) — старт турнира вручную и минимум участников для запуска.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"StartedAtUtc\" timestamptz;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"MinParticipants\" integer NOT NULL DEFAULT 2;");

        // Автозачёт результатов по боевому логу. Включён по умолчанию и для уже
        // существующих турниров: организатору это только экономит работу, а его
        // ручной счёт всё равно перекрывает наш.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"AutoResults\" boolean NOT NULL DEFAULT TRUE;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"AnnounceResults\" boolean NOT NULL DEFAULT TRUE;");

        // Живое табло в закрепе: где висит и какое сообщение переписывать.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"ScoreboardChatId\" bigint;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"ScoreboardMessageId\" integer;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"ScoreboardThreadId\" integer;");

        // Отдельный формат финала. NULL — финал играется как все матчи; так стоит у всех
        // турниров, созданных до этой колонки, и менять их задним числом нельзя.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"FinalBestOf\" integer;");

        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TournamentParticipants"" (
    ""Id"" serial PRIMARY KEY,
    ""TournamentId"" integer NOT NULL REFERENCES ""Tournaments"" (""Id"") ON DELETE CASCADE,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""PlayerName"" varchar(64) NOT NULL,
    ""Seed"" integer NOT NULL DEFAULT 0,
    ""Status"" integer NOT NULL DEFAULT 0,
    ""FinalPlacement"" integer,
    ""JoinedAtUtc"" timestamptz NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_TournamentParticipants_TournamentId_PlayerTag\" ON \"TournamentParticipants\" (\"TournamentId\", \"PlayerTag\");");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_TournamentParticipants_TournamentId_TelegramUserId\" ON \"TournamentParticipants\" (\"TournamentId\", \"TelegramUserId\");");

        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TournamentMatches"" (
    ""Id"" serial PRIMARY KEY,
    ""TournamentId"" integer NOT NULL REFERENCES ""Tournaments"" (""Id"") ON DELETE CASCADE,
    ""Round"" integer NOT NULL,
    ""SlotIndex"" integer NOT NULL,
    ""ParticipantAId"" integer REFERENCES ""TournamentParticipants"" (""Id""),
    ""ParticipantBId"" integer REFERENCES ""TournamentParticipants"" (""Id""),
    ""ScoreA"" integer NOT NULL DEFAULT 0,
    ""ScoreB"" integer NOT NULL DEFAULT 0,
    ""WinnerParticipantId"" integer REFERENCES ""TournamentParticipants"" (""Id""),
    ""Status"" integer NOT NULL DEFAULT 0,
    ""NextMatchId"" integer REFERENCES ""TournamentMatches"" (""Id""),
    ""NextMatchSlot"" integer NOT NULL DEFAULT 0,
    ""UpdatedAtUtc"" timestamptz
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_TournamentMatches_TournamentId_Round_SlotIndex\" ON \"TournamentMatches\" (\"TournamentId\", \"Round\", \"SlotIndex\");");

        // Момент, с которого бои считаются этим матчем, и отметка «счёт проставил бот».
        // У матчей, созданных до автозачёта, ReadyAtUtc пуст — такие бот не трогает
        // и оставляет организатору: без границы по времени он мог бы засчитать
        // случайную встречу тех же соперников.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentMatches\" ADD COLUMN IF NOT EXISTS \"ReadyAtUtc\" timestamptz;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentMatches\" ADD COLUMN IF NOT EXISTS \"AutoResolved\" boolean NOT NULL DEFAULT FALSE;");

        // Слот, опустевший навсегда: команду снял организатор. Отличает «ждём соперника»
        // от «соперника не будет» — иначе матч завис бы в ожидании навечно.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentMatches\" ADD COLUMN IF NOT EXISTS \"SlotAVacated\" boolean NOT NULL DEFAULT FALSE;");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentMatches\" ADD COLUMN IF NOT EXISTS \"SlotBVacated\" boolean NOT NULL DEFAULT FALSE;");

        // Отслеживаемые игровые турниры (живые данные тянутся из CR API по тегу).
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""GameTournaments"" (
    ""Id"" serial PRIMARY KEY,
    ""TournamentTag"" varchar(16) NOT NULL,
    ""Name"" varchar(120) NOT NULL,
    ""Password"" varchar(64),
    ""CreatorTelegramUserId"" bigint NOT NULL,
    ""CreatorName"" varchar(64) NOT NULL,
    ""CreatedAtUtc"" timestamptz NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_GameTournaments_TournamentTag\" ON \"GameTournaments\" (\"TournamentTag\");");

        // Журнал военных боёв (кто/когда отыграл КВ и исход).
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""WarBattles"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanId"" integer NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""PlayerName"" varchar(64) NOT NULL,
    ""BattleTimeUtc"" timestamptz NOT NULL,
    ""Won"" boolean NOT NULL,
    ""CrownsFor"" integer NOT NULL DEFAULT 0,
    ""CrownsAgainst"" integer NOT NULL DEFAULT 0,
    ""SeasonId"" integer NOT NULL,
    ""SectionIndex"" integer NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_WarBattles_ClanId_PlayerTag_BattleTimeUtc\" ON \"WarBattles\" (\"ClanId\", \"PlayerTag\", \"BattleTimeUtc\");");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_WarBattles_ClanId_SeasonId_SectionIndex\" ON \"WarBattles\" (\"ClanId\", \"SeasonId\", \"SectionIndex\");");

        // Привязка, сделанная лидером через /bind (а не самим игроком).
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"LinkedByLeader\" boolean NOT NULL DEFAULT false;");

        // Даты подключения клана / привязки игрока — для статистики роста в панели владельца.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"CreatedAtUtc\" timestamptz;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"CreatedAtUtc\" timestamptz;");

        // Источник данных недели: "live" (текущая война) / "log" (подтверждённый финал).
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"WarSnapshots\" ADD COLUMN IF NOT EXISTS \"Source\" text NOT NULL DEFAULT 'live';");

        // «Что нового»: снимок прошлого визита игрока в Mini App.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"LastVisitAtUtc\" timestamptz;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"LastVisitFame\" integer;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"LastVisitRank\" integer;");

        // Счётчик полученных «пинков» (карточка дисциплины).
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"NudgeCount\" integer NOT NULL DEFAULT 0;");

        // Витрина: значок, который игрок выставил напоказ, и его уровень на момент выбора.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"ShowcaseBadgeKey\" varchar(32);");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"ShowcaseBadgeLevel\" integer NOT NULL DEFAULT 0;");

        // Спонсорство: до какого момента действует и какой фон выбран.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"SponsorUntilUtc\" timestamptz;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"SponsorBackgroundKey\" varchar(32);");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" ADD COLUMN IF NOT EXISTS \"SponsorClanBackgroundKey\" varchar(32);");

        // Эмодзи-аватарки отменены: вместо них состав клана красят градиенты по заслугам.
        // Колонка успела уехать на прод, поэтому убираем её явно, а не молча оставляем.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Players\" DROP COLUMN IF EXISTS \"AvatarEmoji\";");

        // Респекты 👏 — социальная награда между согильдийцами (1 в сутки).
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Respects"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanId"" integer NOT NULL,
    ""FromPlayerTag"" varchar(16) NOT NULL,
    ""FromName"" varchar(64) NOT NULL,
    ""ToPlayerTag"" varchar(16) NOT NULL,
    ""ToName"" varchar(64) NOT NULL,
    ""DayUtc"" varchar(10) NOT NULL,
    ""CreatedAtUtc"" timestamptz NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Respects_FromPlayerTag_DayUtc\" ON \"Respects\" (\"FromPlayerTag\", \"DayUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Respects_ClanId_DayUtc\" ON \"Respects\" (\"ClanId\", \"DayUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Respects_ToPlayerTag\" ON \"Respects\" (\"ToPlayerTag\");");

        // Журнал активных дней: без него DAU считать не из чего.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ActivityDays"" (
    ""Id"" serial PRIMARY KEY,
    ""PlayerId"" integer NOT NULL,
    ""DayUtc"" varchar(10) NOT NULL,
    ""Actions"" integer NOT NULL DEFAULT 0,
    ""FirstSeenUtc"" timestamptz NOT NULL
);");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ActivityDays_PlayerId_DayUtc\" ON \"ActivityDays\" (\"PlayerId\", \"DayUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_ActivityDays_DayUtc\" ON \"ActivityDays\" (\"DayUtc\");");

        // Ежедневный снимок мирового топа: истории у API нет, копим сами.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TopPlayers"" (
    ""Id"" serial PRIMARY KEY,
    ""DayUtc"" varchar(10) NOT NULL,
    ""Rank"" integer NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""Name"" varchar(64) NOT NULL,
    ""ClanName"" varchar(64),
    ""Trophies"" integer NOT NULL DEFAULT 0,
    ""ExpLevel"" integer NOT NULL DEFAULT 0,
    ""DeckCardIds"" varchar(128)
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_TopPlayers_DayUtc_Rank\" ON \"TopPlayers\" (\"DayUtc\", \"Rank\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_TopPlayers_DayUtc\" ON \"TopPlayers\" (\"DayUtc\");");

        // Мета дня из боёв топа: колоды с итогами и пары «карта против карты».
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""MetaDeckDays"" (
    ""Id"" serial PRIMARY KEY,
    ""DayUtc"" varchar(10) NOT NULL,
    ""DeckKey"" varchar(128) NOT NULL,
    ""Games"" integer NOT NULL DEFAULT 0,
    ""Wins"" integer NOT NULL DEFAULT 0,
    ""Draws"" integer NOT NULL DEFAULT 0
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_MetaDeckDays_DayUtc_DeckKey\" ON \"MetaDeckDays\" (\"DayUtc\", \"DeckKey\");");
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""MetaMatchupDays"" (
    ""Id"" serial PRIMARY KEY,
    ""DayUtc"" varchar(10) NOT NULL,
    ""CardKey"" integer NOT NULL,
    ""OppCardKey"" integer NOT NULL,
    ""Games"" integer NOT NULL DEFAULT 0,
    ""Wins"" integer NOT NULL DEFAULT 0
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_MetaMatchupDays_DayUtc_CardKey_OppCardKey\" ON \"MetaMatchupDays\" (\"DayUtc\", \"CardKey\", \"OppCardKey\");");
        // Участники уикенд-челленджа. Билеты считаются из журнала боёв, здесь только кто вступил.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ChallengeEntries"" (
    ""Id"" serial PRIMARY KEY,
    ""EventId"" varchar(32) NOT NULL,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""Name"" varchar(64) NOT NULL,
    ""JoinedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ChallengeEntries_EventId_TelegramUserId\" ON \"ChallengeEntries\" (\"EventId\", \"TelegramUserId\");");

        // Заходы в Mini App с источником: какие кнопки приводят людей
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""AppOpens"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""DayUtc"" varchar(10) NOT NULL,
    ""Source"" varchar(8) NOT NULL,
    ""Dest"" varchar(20) NOT NULL,
    ""Linked"" boolean NOT NULL,
    ""FirstUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_AppOpens_TelegramUserId_DayUtc_Source_Dest\" ON \"AppOpens\" (\"TelegramUserId\", \"DayUtc\", \"Source\", \"Dest\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_AppOpens_DayUtc\" ON \"AppOpens\" (\"DayUtc\");");

        // Опрос «что добавить»: строка на человека
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""FeedbackAnswers"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NULL,
    ""Segment"" varchar(8) NOT NULL,
    ""Wants"" varchar(200) NOT NULL,
    ""Reason"" varchar(20) NULL,
    ""Text"" varchar(500) NULL,
    ""CreatedUtc"" timestamptz NOT NULL,
    ""UpdatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_FeedbackAnswers_TelegramUserId\" ON \"FeedbackAnswers\" (\"TelegramUserId\");");

        // Разведка+: ход военного дня кланов гонки и дни их игроков
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""RaceTicks"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanTag"" varchar(16) NOT NULL,
    ""SeasonId"" integer NOT NULL,
    ""SectionIndex"" integer NOT NULL,
    ""DayIndex"" integer NOT NULL,
    ""SlotUtc"" timestamptz NOT NULL,
    ""Fame"" integer NOT NULL,
    ""DecksUsedToday"" integer NOT NULL,
    ""ActiveToday"" integer NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_RaceTicks_ClanTag_SlotUtc\" ON \"RaceTicks\" (\"ClanTag\", \"SlotUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_RaceTicks_SlotUtc\" ON \"RaceTicks\" (\"SlotUtc\");");
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""RacePlayerDays"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanTag"" varchar(16) NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""Name"" varchar(64) NOT NULL,
    ""SeasonId"" integer NOT NULL,
    ""SectionIndex"" integer NOT NULL,
    ""DayIndex"" integer NOT NULL,
    ""Decks"" integer NOT NULL,
    ""WeekFame"" integer NOT NULL,
    ""FirstPlayUtc"" timestamptz NULL,
    ""LastPlayUtc"" timestamptz NULL,
    ""UpdatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_RacePlayerDays_ClanTag_SeasonId_SectionIndex_DayIndex_PlayerTag\" ON \"RacePlayerDays\" (\"ClanTag\", \"SeasonId\", \"SectionIndex\", \"DayIndex\", \"PlayerTag\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_RacePlayerDays_UpdatedUtc\" ON \"RacePlayerDays\" (\"UpdatedUtc\");");

        // Задания дня: что выпало, что закрыто, серия
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""QuestDays"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""ClanId"" integer NULL,
    ""Day"" varchar(10) NOT NULL,
    ""Quests"" varchar(64) NOT NULL,
    ""DoneMask"" integer NOT NULL DEFAULT 0,
    ""CompletedUtc"" timestamptz NULL,
    ""Streak"" integer NOT NULL DEFAULT 0,
    ""RewardDays"" integer NOT NULL DEFAULT 0,
    ""CreatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_QuestDays_TelegramUserId_Day\" ON \"QuestDays\" (\"TelegramUserId\", \"Day\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_QuestDays_ClanId_Day\" ON \"QuestDays\" (\"ClanId\", \"Day\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_QuestDays_Day\" ON \"QuestDays\" (\"Day\");");

        // Недели КВ игроков из журналов войн - и в чужих кланах
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""RaceLogPlayerWeeks"" (
    ""Id"" serial PRIMARY KEY,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""ClanTag"" varchar(16) NOT NULL,
    ""ClanName"" varchar(64) NOT NULL,
    ""SeasonId"" integer NOT NULL,
    ""SectionIndex"" integer NOT NULL,
    ""IsColosseum"" boolean NOT NULL DEFAULT false,
    ""Fame"" integer NOT NULL,
    ""DecksUsed"" integer NOT NULL,
    ""ClanFame"" integer NOT NULL,
    ""ClanDecks"" integer NOT NULL,
    ""CreatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_RaceLogPlayerWeeks_PlayerTag_ClanTag_SeasonId_SectionIndex\" ON \"RaceLogPlayerWeeks\" (\"PlayerTag\", \"ClanTag\", \"SeasonId\", \"SectionIndex\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_RaceLogPlayerWeeks_ClanTag_SeasonId_SectionIndex\" ON \"RaceLogPlayerWeeks\" (\"ClanTag\", \"SeasonId\", \"SectionIndex\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_RaceLogPlayerWeeks_CreatedUtc\" ON \"RaceLogPlayerWeeks\" (\"CreatedUtc\");");

        // Живые карточки КВ (Telegram-виджеты): одна на клан и язык
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""WarWidgets"" (
    ""Id"" serial PRIMARY KEY,
    ""ClanId"" integer NOT NULL,
    ""Lang"" varchar(4) NOT NULL,
    ""WidgetId"" varchar(64) NOT NULL,
    ""Revision"" bigint NOT NULL DEFAULT 0,
    ""LastData"" varchar(2048) NULL,
    ""CreatedUtc"" timestamptz NOT NULL,
    ""LastShownUtc"" timestamptz NOT NULL,
    ""LastPushedUtc"" timestamptz NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_WarWidgets_ClanId_Lang\" ON \"WarWidgets\" (\"ClanId\", \"Lang\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_WarWidgets_LastShownUtc\" ON \"WarWidgets\" (\"LastShownUtc\");");

        // Оплата через банку Монобанка: заказы с кодом и переводы из выписки
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""JarOrders"" (
    ""Id"" serial PRIMARY KEY,
    ""Code"" varchar(8) NOT NULL,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerId"" integer NULL,
    ""Product"" varchar(8) NOT NULL,
    ""Days"" integer NOT NULL,
    ""AmountUah"" integer NOT NULL,
    ""CreatedUtc"" timestamptz NOT NULL,
    ""PaidUtc"" timestamptz NULL,
    ""PaidKop"" bigint NULL,
    ""Manual"" boolean NOT NULL DEFAULT false
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_JarOrders_Code\" ON \"JarOrders\" (\"Code\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_JarOrders_TelegramUserId_CreatedUtc\" ON \"JarOrders\" (\"TelegramUserId\", \"CreatedUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_JarOrders_CreatedUtc\" ON \"JarOrders\" (\"CreatedUtc\");");
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""JarIncomings"" (
    ""Id"" serial PRIMARY KEY,
    ""MonoTxId"" varchar(64) NOT NULL,
    ""AmountKop"" bigint NOT NULL,
    ""Comment"" varchar(500) NULL,
    ""Sender"" varchar(200) NULL,
    ""TimeUtc"" timestamptz NOT NULL,
    ""OrderId"" integer NULL,
    ""CreatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_JarIncomings_MonoTxId\" ON \"JarIncomings\" (\"MonoTxId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_JarIncomings_TimeUtc\" ON \"JarIncomings\" (\"TimeUtc\");");

        // Шаги к покупке: увидел предложение, нажал «Купить»
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""FunnelEvents"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""DayUtc"" varchar(10) NOT NULL,
    ""Product"" varchar(10) NOT NULL,
    ""Step"" varchar(8) NOT NULL,
    ""Place"" varchar(12) NOT NULL,
    ""FirstUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_FunnelEvents_TelegramUserId_DayUtc_Product_Step_Place\" ON \"FunnelEvents\" (\"TelegramUserId\", \"DayUtc\", \"Product\", \"Step\", \"Place\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_FunnelEvents_DayUtc\" ON \"FunnelEvents\" (\"DayUtc\");");

        // Канал бота: опубликованные посты и черновики новостей
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ChannelPosts"" (
    ""Id"" serial PRIMARY KEY,
    ""Kind"" varchar(16) NOT NULL,
    ""State"" integer NOT NULL,
    ""SourceKey"" varchar(300) NULL,
    ""Title"" varchar(200) NULL,
    ""Text"" text NOT NULL,
    ""PhotoUrl"" varchar(500) NULL,
    ""LinkUrl"" varchar(500) NULL,
    ""ButtonText"" varchar(40) NULL,
    ""ButtonUrl"" varchar(300) NULL,
    ""CreatedUtc"" timestamptz NOT NULL,
    ""PublishedUtc"" timestamptz NULL,
    ""MessageId"" integer NULL,
    ""Error"" varchar(200) NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ChannelPosts_SourceKey\" ON \"ChannelPosts\" (\"SourceKey\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_ChannelPosts_State_CreatedUtc\" ON \"ChannelPosts\" (\"State\", \"CreatedUtc\");");

        // Челленджи блогеров для своих зрителей
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""CreatorChallenges"" (
    ""Id"" serial PRIMARY KEY,
    ""Code"" varchar(16) NOT NULL,
    ""CreatorTelegramUserId"" bigint NOT NULL,
    ""CreatorName"" varchar(64) NOT NULL,
    ""Title"" varchar(60) NOT NULL,
    ""Prize"" varchar(60) NULL,
    ""StartUtc"" timestamptz NOT NULL,
    ""EndUtc"" timestamptz NOT NULL,
    ""CreatedUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_CreatorChallenges_Code\" ON \"CreatorChallenges\" (\"Code\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_CreatorChallenges_CreatorTelegramUserId\" ON \"CreatorChallenges\" (\"CreatorTelegramUserId\");");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"CreatorChallenges\" ADD COLUMN IF NOT EXISTS \"Rule\" varchar(16) NOT NULL DEFAULT 'tickets';");

        // Лига дуэлей 1х1: профили с рейтингом и принятые вызовы.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""DuelProfiles"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""Name"" varchar(64) NOT NULL,
    ""FriendLink"" varchar(400) NOT NULL,
    ""Rating"" integer NOT NULL DEFAULT 1000,
    ""Peak"" integer NOT NULL DEFAULT 1000,
    ""Games"" integer NOT NULL DEFAULT 0,
    ""Wins"" integer NOT NULL DEFAULT 0,
    ""Losses"" integer NOT NULL DEFAULT 0,
    ""Lang"" varchar(8) NULL,
    ""JoinedUtc"" timestamptz NOT NULL,
    ""LastDuelUtc"" timestamptz NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_DuelProfiles_TelegramUserId\" ON \"DuelProfiles\" (\"TelegramUserId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_DuelProfiles_Rating\" ON \"DuelProfiles\" (\"Rating\");");
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Duels"" (
    ""Id"" serial PRIMARY KEY,
    ""BestOf"" integer NOT NULL,
    ""State"" integer NOT NULL,
    ""ATelegramUserId"" bigint NOT NULL,
    ""ATag"" varchar(16) NOT NULL,
    ""AName"" varchar(64) NOT NULL,
    ""BTelegramUserId"" bigint NOT NULL,
    ""BTag"" varchar(16) NOT NULL,
    ""BName"" varchar(64) NOT NULL,
    ""ScoreA"" integer NOT NULL DEFAULT 0,
    ""ScoreB"" integer NOT NULL DEFAULT 0,
    ""RatingA"" integer NOT NULL DEFAULT 0,
    ""RatingB"" integer NOT NULL DEFAULT 0,
    ""DeltaA"" integer NOT NULL DEFAULT 0,
    ""DeltaB"" integer NOT NULL DEFAULT 0,
    ""Rated"" boolean NOT NULL DEFAULT false,
    ""AcceptedUtc"" timestamptz NOT NULL,
    ""FinishedUtc"" timestamptz NULL,
    ""CheckedUtc"" timestamptz NULL,
    ""ChatId"" bigint NULL,
    ""MessageId"" integer NULL,
    ""InlineMessageId"" varchar(128) NULL,
    ""Lang"" varchar(8) NULL
);");
        // Турниры для блогеров: режим дружеского боя и ключ виджетов OBS
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"GameMode\" varchar(24) NULL;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"OverlayKey\" varchar(32) NULL;");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Tournaments_OverlayKey\" ON \"Tournaments\" (\"OverlayKey\");");
        // Режим дружеского боя - добавлен позже таблицы
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Duels\" ADD COLUMN IF NOT EXISTS \"Mode\" varchar(24) NULL;");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Duels_InlineMessageId\" ON \"Duels\" (\"InlineMessageId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Duels_ChatId_MessageId\" ON \"Duels\" (\"ChatId\", \"MessageId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Duels_State\" ON \"Duels\" (\"State\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Duels_ATelegramUserId\" ON \"Duels\" (\"ATelegramUserId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Duels_BTelegramUserId\" ON \"Duels\" (\"BTelegramUserId\");");

        // Бои топа колода против колоды - для статистики матчапа в разборе боя.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""MetaBattles"" (
    ""Id"" serial PRIMARY KEY,
    ""DayUtc"" varchar(10) NOT NULL,
    ""DeckA"" varchar(128) NOT NULL,
    ""DeckB"" varchar(128) NOT NULL,
    ""Result"" integer NOT NULL DEFAULT 0
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_MetaBattles_DayUtc\" ON \"MetaBattles\" (\"DayUtc\");");

        // Бои привязанных игроков для личного разбора: API хранит только 25 последних.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""PlayerBattles"" (
    ""Id"" serial PRIMARY KEY,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""BattleTimeUtc"" timestamptz NOT NULL,
    ""Type"" varchar(48) NOT NULL,
    ""Result"" integer NOT NULL DEFAULT 0,
    ""CrownsFor"" integer NOT NULL DEFAULT 0,
    ""CrownsAgainst"" integer NOT NULL DEFAULT 0,
    ""DeckKey"" varchar(128) NOT NULL,
    ""OppDeckKey"" varchar(128) NOT NULL,
    ""ElixirLeaked"" double precision,
    ""TrophyChange"" integer
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_PlayerBattles_PlayerTag_BattleTimeUtc\" ON \"PlayerBattles\" (\"PlayerTag\", \"BattleTimeUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_PlayerBattles_BattleTimeUtc\" ON \"PlayerBattles\" (\"BattleTimeUtc\");");

        // Трекер боёв: соперник, режим, архетип, разница уровней и подробности боя.
        foreach (var column in new[]
        {
            "\"OppTag\" varchar(16)",
            "\"OppName\" varchar(32)",
            "\"GameModeId\" integer",
            "\"DeckSelection\" varchar(24)",
            "\"OppArchetype\" varchar(24)",
            "\"LevelGap\" double precision",
            "\"DetailJson\" text",
        })
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"PlayerBattles\" ADD COLUMN IF NOT EXISTS {column};");

        // Настройки сервиса, которые владелец меняет из панели без передеплоя.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ServiceSettings"" (
    ""Id"" serial PRIMARY KEY,
    ""Key"" varchar(64) NOT NULL,
    ""Value"" varchar(2000) NOT NULL,
    ""UpdatedAtUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ServiceSettings_Key\" ON \"ServiceSettings\" (\"Key\");");

        // Сообщения между кланами: хранятся ради ограничения «раз в сутки на пару».
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ClanMessages"" (
    ""Id"" serial PRIMARY KEY,
    ""FromClanId"" integer NOT NULL REFERENCES ""Clans"" (""Id"") ON DELETE CASCADE,
    ""ToClanId"" integer NOT NULL REFERENCES ""Clans"" (""Id"") ON DELETE CASCADE,
    ""SentByTelegramUserId"" bigint NOT NULL,
    ""SentByName"" varchar(64) NOT NULL,
    ""Kind"" integer NOT NULL DEFAULT 0,
    ""Text"" varchar(300) NOT NULL,
    ""SentAtUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_ClanMessages_Pair\" ON \"ClanMessages\" (\"FromClanId\", \"ToClanId\", \"SentAtUtc\");");

        // Выключатель входящих сообщений у клана.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"AcceptsClanMail\" boolean NOT NULL DEFAULT TRUE;");

        // Откуда пришли люди и докуда дошли - воронка рекламных кампаний и рефералов.
        // Длины с запасом относительно того, что пропускает код: колонка, упавшая на
        // длине, однажды уже молча съела оплату.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Acquisitions"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""Source"" varchar(64) NOT NULL,
    ""ReferrerTelegramUserId"" bigint,
    ""StartedAtUtc"" timestamptz NOT NULL,
    ""LinkedAtUtc"" timestamptz,
    ""ClanConnectedAtUtc"" timestamptz
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Acquisitions_TelegramUserId\" ON \"Acquisitions\" (\"TelegramUserId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Acquisitions_Source\" ON \"Acquisitions\" (\"Source\");");
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Campaigns"" (
    ""Id"" serial PRIMARY KEY,
    ""Code"" varchar(64) NOT NULL,
    ""Name"" varchar(200) NOT NULL,
    ""CreatedAtUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Campaigns_Code\" ON \"Campaigns\" (\"Code\");");

        // Оплаты спонсорства звёздами. Уникальный номер платежа - защита от двойной
        // выдачи при повторной доставке от Telegram.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""SponsorPayments"" (
    ""Id"" serial PRIMARY KEY,
    ""PayerTelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""Stars"" integer NOT NULL,
    ""Days"" integer NOT NULL,
    ""TelegramChargeId"" text NOT NULL,
    ""PaidAtUtc"" timestamptz NOT NULL
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SponsorPayments_TelegramChargeId\" ON \"SponsorPayments\" (\"TelegramChargeId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_SponsorPayments_PaidAtUtc\" ON \"SponsorPayments\" (\"PaidAtUtc\");");
        // Номер платежа без ограничения длины. Был varchar(128), а номера платежей
        // звёздами длинные: вставка падала, и оплаченное спонсорство не выдавалось.
        // SQLite длину не проверяет, поэтому локально это не всплывало вовсе.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"SponsorPayments\" ALTER COLUMN \"TelegramChargeId\" TYPE text;");
        // Журнал продаж общий на все товары: вид товара и отметка о возврате.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"SponsorPayments\" ADD COLUMN IF NOT EXISTS \"Kind\" varchar(16) NOT NULL DEFAULT 'sponsor';");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"SponsorPayments\" ADD COLUMN IF NOT EXISTS \"RefundedAtUtc\" timestamptz;");

        // Выдачи платного доступа (Плюс): покупки, триалы, подарки - по аккаунту Telegram.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Entitlements"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""Sku"" varchar(24) NOT NULL,
    ""Source"" varchar(16) NOT NULL,
    ""Days"" integer NOT NULL DEFAULT 0,
    ""UntilUtc"" timestamptz NOT NULL,
    ""PlayerTag"" varchar(16),
    ""Stars"" integer NOT NULL DEFAULT 0,
    ""ChargeId"" text,
    ""CreatedAtUtc"" timestamptz NOT NULL,
    ""RevokedAtUtc"" timestamptz
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Entitlements_TelegramUserId_Sku\" ON \"Entitlements\" (\"TelegramUserId\", \"Sku\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Entitlements_ChargeId\" ON \"Entitlements\" (\"ChargeId\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_Entitlements_PlayerTag\" ON \"Entitlements\" (\"PlayerTag\");");

        // Личные настройки оповещений («Стоп-тильт») и их состояние.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""PlayerAlertPrefs"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""TiltAlerts"" boolean,
    ""LastAlertBattleUtc"" timestamptz,
    ""LastAlertSentUtc"" timestamptz,
    ""AlertDay"" varchar(10),
    ""AlertsToday"" integer NOT NULL DEFAULT 0,
    ""DmBlocked"" boolean NOT NULL DEFAULT FALSE
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_PlayerAlertPrefs_TelegramUserId\" ON \"PlayerAlertPrefs\" (\"TelegramUserId\");");

        // «Стоп-тильт» v2: правила, пауза, бесплатные сигналы, язык и часовой пояс.
        foreach (var column in new[]
        {
            "\"Lang\" varchar(8)",
            "\"TzOffsetMinutes\" integer",
            "\"FreeSignalsLeft\" integer NOT NULL DEFAULT 2",
            "\"LossThreshold\" integer NOT NULL DEFAULT 2",
            "\"DailyLossLimit\" integer",
            "\"QuietHours\" boolean NOT NULL DEFAULT TRUE",
            "\"PauseUntilUtc\" timestamptz",
            "\"MutedUntilUtc\" timestamptz",
            "\"IntroSentUtc\" timestamptz",
            "\"LimitAlertDay\" varchar(10)",
            // Трекер боёв
            "\"TrackerEnabled\" boolean NOT NULL DEFAULT FALSE",
            "\"TrackerWatermarkUtc\" timestamptz",
            "\"TrackerCardMessageId\" integer",
            "\"TrackerCardStartUtc\" timestamptz",
            "\"TrackerMutedUntilUtc\" timestamptz",
            "\"TrackerHintBattleUtc\" timestamptz",
            // Личная скидка на Плюс
            "\"PromoPrice7\" integer",
            "\"PromoPrice30\" integer",
            "\"PromoUntilUtc\" timestamptz",
            // Отказ от утреннего дайджеста
            "\"DigestOff\" boolean NOT NULL DEFAULT FALSE",
            // Отказ от вечернего «серия заданий сгорит»
            "\"QuestRemindOff\" boolean NOT NULL DEFAULT FALSE",
        })
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"PlayerAlertPrefs\" ADD COLUMN IF NOT EXISTS {column};");

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Entitlements\" ADD COLUMN IF NOT EXISTS \"GiverTelegramUserId\" bigint;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Entitlements\" ADD COLUMN IF NOT EXISTS \"ReminderSentUtc\" timestamptz;");

        // Журнал сигналов «Стоп-тильта»: итог захода и «пауза работает».
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TiltAlerts"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUserId"" bigint NOT NULL,
    ""PlayerTag"" varchar(16) NOT NULL,
    ""Kind"" varchar(16) NOT NULL,
    ""SentUtc"" timestamptz NOT NULL,
    ""TriggerBattleUtc"" timestamptz NOT NULL,
    ""SessionStartUtc"" timestamptz NOT NULL,
    ""LossStreak"" integer NOT NULL DEFAULT 0,
    ""MessageId"" integer,
    ""Free"" boolean NOT NULL DEFAULT FALSE,
    ""Lang"" varchar(8) NOT NULL DEFAULT 'ru',
    ""Text"" text,
    ""Choice"" varchar(8),
    ""ChoiceUtc"" timestamptz,
    ""ResumeSentUtc"" timestamptz,
    ""SummaryUtc"" timestamptz,
    ""SessionWins"" integer NOT NULL DEFAULT 0,
    ""SessionLosses"" integer NOT NULL DEFAULT 0,
    ""SessionTrophies"" integer NOT NULL DEFAULT 0,
    ""AfterWins"" integer NOT NULL DEFAULT 0,
    ""AfterLosses"" integer NOT NULL DEFAULT 0
);");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_TiltAlerts_TelegramUserId_SentUtc\" ON \"TiltAlerts\" (\"TelegramUserId\", \"SentUtc\");");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_TiltAlerts_SentUtc\" ON \"TiltAlerts\" (\"SentUtc\");");

        // Страница клана на Аллее: оформление и девиз.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"PageDesignKey\" varchar(32);");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Clans\" ADD COLUMN IF NOT EXISTS \"Motto\" varchar(160);");

        // Модераторы сервиса: кому владелец открыл панель на просмотр.
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ServiceModerators"" (
    ""Id"" serial PRIMARY KEY,
    ""TelegramUsername"" varchar(32) NOT NULL,
    ""TelegramUserId"" bigint,
    ""Permissions"" integer NOT NULL DEFAULT 0,
    ""Note"" varchar(200),
    ""AddedAtUtc"" timestamptz NOT NULL,
    ""AddedByTelegramUserId"" bigint NOT NULL,
    ""FirstSeenAtUtc"" timestamptz
);");
        // Колонка появилась после первой версии таблицы: CREATE TABLE IF NOT EXISTS
        // в уже существующую её не дотянет.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"ServiceModerators\" ADD COLUMN IF NOT EXISTS \"Permissions\" integer NOT NULL DEFAULT 0;");

        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ServiceModerators_TelegramUsername\" ON \"ServiceModerators\" (\"TelegramUsername\");");
        // Частичный: у неподтверждённых записей id пуст, и такие не должны мешать друг другу.
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ServiceModerators_TelegramUserId\" ON \"ServiceModerators\" (\"TelegramUserId\") WHERE \"TelegramUserId\" IS NOT NULL;");

        // Парные турниры: формат, дата старта и команда участника.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"Mode\" integer NOT NULL DEFAULT 0;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ADD COLUMN IF NOT EXISTS \"StartsAtUtc\" timestamptz;");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentParticipants\" ADD COLUMN IF NOT EXISTS \"TeamName\" varchar(64);");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentParticipants\" ADD COLUMN IF NOT EXISTS \"PartnerPlayerTag\" varchar(16);");
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"TournamentParticipants\" ADD COLUMN IF NOT EXISTS \"PartnerPlayerName\" varchar(64);");

        // Ссылку на клан теперь можно добавить позже — снимаем NOT NULL.
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"Tournaments\" ALTER COLUMN \"ClanInviteLink\" DROP NOT NULL;");
    }

    /// <summary>Убирает все пробельные символы (включая \r\n) из токена. null, если пусто.</summary>
    public static string? CleanToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = string.Concat(raw.Where(c => !char.IsWhiteSpace(c)));
        return cleaned.Length > 0 ? cleaned : null;
    }

    /// <summary>
    /// Render даёт DATABASE_URL вида postgres://user:pass@host:5432/db —
    /// Npgsql ждёт классическую строку подключения.
    /// </summary>
    private static string ConvertPostgresUrl(string url)
    {
        if (!url.StartsWith("postgres", StringComparison.OrdinalIgnoreCase))
            return url; // уже обычная строка подключения — отдаём как есть

        var uri = new Uri(url);
        var userInfo = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(userInfo[0]);
        var pass = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
        var port = uri.Port > 0 ? uri.Port : 5432;
        var database = uri.AbsolutePath.TrimStart('/');

        // Internal Render host (dpg-*) не требует SSL; внешние хосты — требуют.
        // SSL Mode=Prefer: используем SSL если доступен, иначе без него.
        return $"Host={uri.Host};Port={port};Database={database};Username={user};Password={pass};" +
               "SSL Mode=Prefer;Trust Server Certificate=true";
    }
}


/// <summary>
/// Адреса нарисованных карточек (см. ICardUrls).
///
/// К адресу добавляется десятиминутная метка: Telegram кэширует скачанное фото по
/// URL и без изменения адреса неделями показывал бы одну и ту же картинку. Чаще
/// менять нельзя — сведём на нет и его кэш, и наш.
/// </summary>
internal sealed class CardUrls(string? baseUrl, string? signKey = null) : ClanWarTracker.Application.Notifications.ICardUrls
{
    public string? Summary(ClanWarTracker.Application.Notifications.SummaryCard card) =>
        string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(signKey)
            ? null
            : $"{baseUrl}/api/img/sum/{ClanWarTracker.Application.Notifications.SummaryCard.Encode(card, signKey)}.jpg";

    public string? Card(string kind, string playerTag)
    {
        if (string.IsNullOrEmpty(baseUrl)) return null;
        var bucket = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute / 10;
        return $"{baseUrl}/api/img/{kind}/{playerTag.TrimStart('#')}.jpg?v={bucket}";
    }
}
