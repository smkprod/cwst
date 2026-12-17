using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Worker;

/// <summary>
/// Фоновый воркер: каждые 30 минут — напоминания/отчёты, отдельно каждые 10 минут —
/// снапшоты войны (чаще = точнее дневные дельты медалей игроков), и раз в сутки —
/// «последний звонок» перед концом дня.
/// </summary>
public class WarCheckWorker(IServiceScopeFactory scopeFactory, ILogger<WarCheckWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    // Снапшоты снимаем чаще основного цикла: финальный снимок дня всегда свежий (в пределах
    // 10 минут до сброса в 10:00 UTC), поэтому «медали за день» по каждому игроку точнее.
    private static readonly TimeSpan SnapshotInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Такт автозачёта турнирных результатов. Двадцать секунд — это шаг сетки, а не
    /// частота запросов: сам use case решает, какие матчи сейчас смотреть, и пока никто
    /// не играет, такт обходится одним запросом к базе раз в минуту.
    ///
    /// Частить приходится ради людей, а не ради данных: пара доиграла серию и сидит ждёт,
    /// когда бот её закроет, чтобы идти в следующий раунд. Десять минут такого ожидания
    /// обесценивают всю автоматику — проще было вбить счёт руками.
    /// </summary>
    private static readonly TimeSpan TournamentResultsInterval = TimeSpan.FromSeconds(20);
    /// <summary>
    /// Наборы ключей «это уже отправлено». Живут в памяти ради скорости, но дублируются
    /// в БД: рестарт воркера не должен приводить к повторной рассылке. Именно из-за
    /// потери этих наборов при деплое бот заново поздравлял всех, кто уже набрал 900,
    /// — условие «набрал 900» истинно до конца военного дня, так что срабатывало снова.
    /// </summary>
    private readonly HashSet<string> _reportedDays = [];
    private readonly HashSet<string> _finalCallKeys = [];
    private readonly HashSet<string> _reminderChatKeys = [];
    private readonly HashSet<string> _briefingKeys = [];
    private readonly HashSet<string> _perfectDayKeys = [];
    private readonly HashSet<string> _respectDigestKeys = [];
    private readonly HashSet<string> _morningDigestKeys = [];
    private readonly HashSet<string> _dayRecapKeys = [];

    private const string KindReport = "dailyreport";
    private const string KindFinalCall = "finalcall";
    private const string KindReminder = "reminder";
    private const string KindBriefing = "briefing";
    private const string KindPerfectDay = "perfectday";
    private const string KindRespectDigest = "respectdigest";
    private const string KindMorningDigest = "morningdigest";
    private const string KindDayRecap = "dayrecap";

    /// <summary>
    /// Такт дневных итогов. Пять минут, а не полчаса: утренний дайджест созревает в
    /// 10:00 у каждого по его часам, и опоздание на полчаса уже заметно.
    /// </summary>
    private static readonly TimeSpan DailyDigestInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Как далеко в прошлое поднимаем отметки при старте. Все наши уведомления привязаны
    /// к военной неделе, так что двух недель хватает с запасом; хранить больше незачем.
    /// </summary>
    private static readonly TimeSpan KeyHistory = TimeSpan.FromDays(14);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RestoreSentKeysAsync(stoppingToken);

        await Task.WhenAll(
            RunPeriodicChecksAsync(stoppingToken),
            RunSnapshotLoopAsync(stoppingToken),
            RunFinalCallLoopAsync(stoppingToken),
            RunTournamentResultsLoopAsync(stoppingToken),
            RunTiltLoopAsync(stoppingToken),
            RunDailyDigestLoopAsync(stoppingToken),
            RunChannelLoopAsync(stoppingToken),
            RunJarLoopAsync(stoppingToken),
            RunClanChallengeLoopAsync(stoppingToken),
            RunScheduledBroadcastLoopAsync(stoppingToken));
    }

    /// <summary>Отложенные рассылки владельца: раз в минуту отправляем созревшие.</summary>
    private async Task RunScheduledBroadcastLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var sent = await scope.ServiceProvider.GetRequiredService<ScheduledBroadcastUseCase>().TickAsync(stoppingToken);
                if (sent > 0) logger.LogInformation("Scheduled broadcasts sent: {Count}", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled broadcast tick failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Челленджи внутри клана: раз в 15 минут записываем медали участников, по сроку
    /// или со сменой недели КВ - итог картинкой в чат клана.
    /// </summary>
    private async Task RunClanChallengeLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var finished = await scope.ServiceProvider.GetRequiredService<ClanChallengeUseCase>().TickAsync(stoppingToken);
                if (finished > 0) logger.LogInformation("Clan challenges finished: {Count}", finished);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Clan challenge tick failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Банка Монобанка: раз в минуту читаем выписку и выдаём оплаченное по коду в
    /// комментарии. Без ключа или при выключенной оплате такт - один запрос к базе.
    /// </summary>
    private async Task RunJarLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(JarPaymentUseCase.PollEvery);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var jar = scope.ServiceProvider.GetRequiredService<JarPaymentUseCase>();
                var r = await jar.TickAsync(stoppingToken);
                if (r.Paid > 0 || r.NewTx > 0) logger.LogInformation("Jar: {New} new payments, {Paid} orders paid", r.NewTx, r.Paid);
                if (r.Error is not null) logger.LogWarning("Jar poll failed: {Error}", r.Error);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Jar poll failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Канал бота: автопосты по расписанию, новые карты и новости из лент. Когда что
    /// созрело, решает сам use case; без подключённого канала такт - один запрос к базе.
    /// </summary>
    private async Task RunChannelLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(DailyDigestInterval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var channel = scope.ServiceProvider.GetRequiredService<ChannelUseCase>();
                var r = await channel.TickAsync(stoppingToken);
                if (r.Published > 0 || r.Drafts > 0)
                    logger.LogInformation("Channel: published {Published}, new drafts {Drafts}", r.Published, r.Drafts);

                // Авторская колонка - раз в день, своё мнение от нейросети по данным бота
                var column = scope.ServiceProvider.GetRequiredService<ChannelColumnUseCase>();
                if (await column.TickAsync(stoppingToken)) logger.LogInformation("Channel column written");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Channel tick failed");
            }

            // Разбор меты нейросетью для билдера колод - раз в сутки, утром по Киеву
            try
            {
                using var scope = scopeFactory.CreateScope();
                var analyst = scope.ServiceProvider.GetRequiredService<MetaAnalystUseCase>();
                if (await analyst.TickAsync(stoppingToken)) logger.LogInformation("Meta analyst report updated");
                // Связи карт и роли новых карт для конструктора колод - тоже раз в сутки
                var knowledge = scope.ServiceProvider.GetRequiredService<CardKnowledgeUseCase>();
                if (await knowledge.TickAsync(stoppingToken)) logger.LogInformation("Card knowledge updated");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Meta analyst failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// «Стоп-тильт» - своим циклом раз в минуту, а не в десятиминутном цикле снимков:
    /// сигнал, пришедший через десять минут после второго поражения, приходит посреди
    /// четвёртого боя. Кого читать часто, а кого редко, решает сам use case.
    /// </summary>
    private async Task RunTiltLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var tilt = scope.ServiceProvider.GetRequiredService<TiltWatchUseCase>();
                var s = await tilt.ExecuteAsync(stoppingToken);
                if (s.Alerts > 0 || s.Undelivered > 0 || s.Summaries > 0 || s.Resumes > 0)
                    logger.LogInformation(
                        "Stop-tilt: watched {Watched}, synced {Synced}, sent {Sent}, undelivered {Undelivered}, resumes {Resumes}, summaries {Summaries}",
                        s.Watched, s.Synced, s.Alerts, s.Undelivered, s.Resumes, s.Summaries);
                if (s.Cards > 0 || s.TrackerSummaries > 0)
                    logger.LogInformation("Battle tracker: cards {Cards}, edits {Edits}, summaries {Summaries}",
                        s.Cards, s.CardEdits, s.TrackerSummaries);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Stop-tilt watch failed");
            }

            // Уикенд-челлендж: пока идёт, по кругу подтягиваем бои участников, чтобы
            // таблица жила и у тех, кто страницу не открывает.
            try
            {
                using var scope = scopeFactory.CreateScope();
                var ch = scope.ServiceProvider.GetRequiredService<ChallengeUseCase>();
                await ch.SyncAsync(40, stoppingToken);
                var finished = await ch.FinishAsync(stoppingToken);
                if (finished > 0) logger.LogInformation("Challenge results sent to {Count} participants", finished);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Challenge sync failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Дневные итоги: утренний дайджест в личку (10:00 по местному времени игрока) и
    /// вечерние итоги клана в чат (21:00 по Киеву). Когда пора, решают сами use case'ы;
    /// отметки об отправленном переживают рестарт, поэтому повторов нет.
    /// </summary>
    private async Task RunDailyDigestLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(DailyDigestInterval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var digest = scope.ServiceProvider.GetRequiredService<SendMorningDigestUseCase>();
                var s = await digest.ExecuteAsync(_morningDigestKeys, stoppingToken);
                await PersistKeysAsync(KindMorningDigest, _morningDigestKeys, stoppingToken);
                if (s.Sent > 0 || s.Blocked > 0 || s.Failed > 0)
                    logger.LogInformation(
                        "Morning digest: due {Due}, sent {Sent}, skipped {Skipped}, blocked {Blocked}, failed {Failed}",
                        s.Due, s.Sent, s.Skipped, s.Blocked, s.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Morning digest failed");
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var recap = scope.ServiceProvider.GetRequiredService<SendClanDayRecapUseCase>();
                var sent = await recap.ExecuteAsync(_dayRecapKeys, stoppingToken);
                await PersistKeysAsync(KindDayRecap, _dayRecapKeys, stoppingToken);
                if (sent > 0) logger.LogInformation("Clan day recap posted to {Count} chats", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Clan day recap failed");
            }

            // Живые карточки КВ (Telegram-виджеты): свежие цифры во всех чатах и пересылках
            try
            {
                using var scope = scopeFactory.CreateScope();
                var widgets = scope.ServiceProvider.GetRequiredService<WarWidgetUseCase>();
                var pushed = await widgets.RefreshAsync(stoppingToken);
                if (pushed > 0) logger.LogInformation("War widgets refreshed: {Count}", pushed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "War widget refresh failed");
            }

            // Задания дня: дозакрыть дни, доигранные без захода в приложение, и вечером
            // напомнить тем, у кого серия сгорит в полночь
            try
            {
                using var scope = scopeFactory.CreateScope();
                var quests = scope.ServiceProvider.GetRequiredService<DailyQuestsUseCase>();
                var sent = await quests.TickAsync(stoppingToken);
                if (sent > 0) logger.LogInformation("Quest streak reminders sent: {Count}", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily quests tick failed");
            }

            // «Военный штаб»: в среду вечером - проверка перед КВ в чаты кланов с Клан Про
            try
            {
                using var scope = scopeFactory.CreateScope();
                var prep = scope.ServiceProvider.GetRequiredService<WarPrepUseCase>();
                var posted = await prep.TickAsync(stoppingToken);
                if (posted > 0) logger.LogInformation("Pre-war check posted to {Count} clan chats", posted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Pre-war check failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Автозачёт результатов турниров по боевому логу участников.</summary>
    private async Task RunTournamentResultsLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TournamentResultsInterval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var auto = scope.ServiceProvider.GetRequiredService<AutoResolveTournamentMatchesUseCase>();
                var matches = await auto.ExecuteAsync(stoppingToken);
                if (matches > 0) logger.LogInformation("Auto-resolved {Count} tournament matches", matches);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Tournament auto-results failed");
            }

            // Дуэли 1х1: тот же такт - пара доиграла и ждёт счёт в чате.
            try
            {
                using var scope = scopeFactory.CreateScope();
                var duels = scope.ServiceProvider.GetRequiredService<DuelUseCase>();
                var closed = await duels.PollAsync(stoppingToken);
                if (closed > 0) logger.LogInformation("Duels closed: {Count}", closed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Duel polling failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Последняя причина, по которой снимок топа не собрался. Нужна только чтобы не
    /// писать одно и то же каждые десять минут: цикл частый, а сломанный рейтинг
    /// ломается надолго, и сто сорок одинаковых строк в сутки лог не улучшат.
    /// </summary>
    private string? _lastTopProblem;

    /// <summary>
    /// Журналы привязанных игроков читаем раз в три часа: API хранит 25 боёв, а
    /// столько активный игрок сыгрывает за вечер. В памяти, а не в базе: после
    /// рестарта лишний проход стоит пары сотен запросов, а не потери данных.
    /// </summary>
    private static readonly TimeSpan BattleSyncInterval = TimeSpan.FromHours(3);
    private DateTime _lastBattleSyncUtc = DateTime.MinValue;

    /// <summary>
    /// Пишет в лог итог сбора мирового топа.
    ///
    /// Раньше здесь было «если что-то записали — сообщи», то есть неудача не оставляла
    /// вообще ничего. Ровно поэтому снимок не собирался две недели, а узнали об этом
    /// не из логов, а от человека, который открыл вкладку и увидел «ещё собираем».
    /// </summary>
    private void LogTopHarvest(HarvestTopPlayersUseCase.HarvestResult result)
    {
        if (result.Rows > 0)
        {
            logger.LogInformation("Captured top-{Count} snapshot", result.Rows);
            _lastTopProblem = null;
            return;
        }

        // Снимок за сегодня уже есть — это штатный исход почти каждого тика.
        if (result.AlreadyDone) return;

        if (result.Skipped == _lastTopProblem) return;
        _lastTopProblem = result.Skipped;
        logger.LogWarning("Top snapshot not captured: {Reason}", result.Skipped);
    }

    /// <summary>Поднимает отметки об уже отправленном из БД и подчищает совсем старые.</summary>
    private async Task RestoreSentKeysAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var log = scope.ServiceProvider.GetRequiredService<ISentNotificationRepository>();
            var since = DateTime.UtcNow - KeyHistory;

            foreach (var (kind, set) in Sets())
            {
                var stored = await log.GetKeysAsync(kind, since, ct);
                set.UnionWith(stored);
                // Помечаем поднятое как уже сохранённое, иначе первый же тик попробует
                // записать всё заново и словит нарушение уникального индекса на каждом ключе.
                _persisted[kind] = stored;
            }

            await log.PurgeOlderThanAsync(since, ct);

            var total = Sets().Sum(x => x.Set.Count);
            logger.LogInformation("Restored {Count} sent-notification keys", total);
        }
        catch (Exception ex)
        {
            // Не подняли отметки — худшее, что случится, это повтор одного сообщения.
            // Останавливать из-за этого весь воркер куда хуже.
            logger.LogError(ex, "Could not restore sent-notification keys");
        }
    }

    private (string Kind, HashSet<string> Set)[] Sets() =>
    [
        (KindReport, _reportedDays),
        (KindFinalCall, _finalCallKeys),
        (KindReminder, _reminderChatKeys),
        (KindBriefing, _briefingKeys),
        (KindPerfectDay, _perfectDayKeys),
        (KindRespectDigest, _respectDigestKeys),
        (KindMorningDigest, _morningDigestKeys),
        (KindDayRecap, _dayRecapKeys),
    ];

    /// <summary>
    /// Записывает в БД ключи, добавленные use case'ом за этот проход. Сравниваем с тем,
    /// что уже сохранено, — так use case'ы остаются в неведении про хранилище.
    /// </summary>
    private async Task PersistKeysAsync(string kind, HashSet<string> set, CancellationToken ct)
    {
        var known = _persisted.GetOrAdd(kind, _ => []);

        var fresh = set.Where(k => !known.Contains(k)).ToList();
        if (fresh.Count == 0) return;

        try
        {
            using var scope = scopeFactory.CreateScope();
            var log = scope.ServiceProvider.GetRequiredService<ISentNotificationRepository>();
            // Без токена остановки: при деплое он уже отменён, и отметки последнего прохода
            // терялись - после рестарта те же сообщения уходили второй раз.
            foreach (var key in fresh)
            {
                await log.AddAsync(kind, key, CancellationToken.None);
                known.Add(key);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not persist sent-notification keys for {Kind}", kind);
        }
    }

    /// <summary>
    /// Что уже лежит в БД — чтобы не переписывать одно и то же каждый тик. Concurrent:
    /// пишут сюда сразу несколько циклов, а обычный Dictionary от параллельной записи
    /// может сломаться и зациклиться.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>> _persisted = new();

    private async Task RunPeriodicChecksAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var useCase = scope.ServiceProvider.GetRequiredService<SendRemindersUseCase>();
                await useCase.ExecuteAsync(_reminderChatKeys, stoppingToken);
                await PersistKeysAsync(KindReminder, _reminderChatKeys, stoppingToken);
                logger.LogInformation("Reminder check completed at {Time}", DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Reminder check failed");
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var report = scope.ServiceProvider.GetRequiredService<SendDailyReportUseCase>();
                var sent = await report.ExecuteAsync(_reportedDays, stoppingToken);
                await PersistKeysAsync(KindReport, _reportedDays, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent {Count} daily war reports", sent);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily report failed");
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var warStart = scope.ServiceProvider.GetRequiredService<SendWarStartUseCase>();
                var sent = await warStart.ExecuteAsync(stoppingToken);
                if (sent > 0) logger.LogInformation("Announced war start to {Count} clans", sent);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "War start announcement failed");
            }

            try
            {
                // Журнал военных боёв (кто/когда отыграл КВ + исход). Отдельный scope.
                using var scope = scopeFactory.CreateScope();
                var battles = scope.ServiceProvider.GetRequiredService<CaptureWarBattlesUseCase>();
                var n = await battles.ExecuteAsync(stoppingToken);
                if (n > 0) logger.LogInformation("Captured {Count} war battles", n);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "War battle capture failed");
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var smartAlert = scope.ServiceProvider.GetRequiredService<SendSmartAlertUseCase>();
                await smartAlert.ExecuteAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Smart alert failed");
            }

            try
            {
                // Утренний брифинг лидера: личная сводка-план в начале военного дня.
                using var scope = scopeFactory.CreateScope();
                var briefing = scope.ServiceProvider.GetRequiredService<SendLeaderBriefingUseCase>();
                var sent = await briefing.ExecuteAsync(_briefingKeys, stoppingToken);
                await PersistKeysAsync(KindBriefing, _briefingKeys, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent leader briefings to {Count} clans", sent);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Leader briefing failed");
            }

            try
            {
                // Вечерний топ респектов дня в чат клана.
                using var scope = scopeFactory.CreateScope();
                var digest = scope.ServiceProvider.GetRequiredService<SendRespectDigestUseCase>();
                var sent = await digest.ExecuteAsync(_respectDigestKeys, stoppingToken);
                await PersistKeysAsync(KindRespectDigest, _respectDigestKeys, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent {Count} respect digests", sent);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Respect digest failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Отдельный частый цикл снапшотов (каждые 10 минут). Снимок идемпотентен (upsert по
    /// ключу дня), поэтому «снимок текущего дня» постоянно обновляется свежими данными —
    /// к моменту сброса дня он отстаёт не более чем на 10 минут, и дневные дельты медалей
    /// по каждому игроку считаются точнее. GetCurrentWarAsync кэшируется на 2 минуты, так
    /// что лишней нагрузки на CR API почти нет.
    /// </summary>
    private async Task RunSnapshotLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SnapshotInterval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var capture = scope.ServiceProvider.GetRequiredService<CaptureWarSnapshotsUseCase>();
                var count = await capture.ExecuteAsync(stoppingToken);
                if (count > 0) logger.LogInformation("Captured {Count} war snapshots", count);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Snapshot capture failed");
            }

            try
            {
                // Поздравление «900 за день» — в частом цикле, чтобы прилетало в чат
                // почти сразу после четвёртой победы, пока эмоция горячая.
                using var scope = scopeFactory.CreateScope();
                var perfectDay = scope.ServiceProvider.GetRequiredService<SendPerfectDayUseCase>();
                var sent = await perfectDay.ExecuteAsync(_perfectDayKeys, stoppingToken);
                await PersistKeysAsync(KindPerfectDay, _perfectDayKeys, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent {Count} perfect-day congrats", sent);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Perfect day congrats failed");
            }

            try
            {
                // Снимок мирового топа — раз в сутки. Сам use case проверяет, есть ли
                // уже снимок за сегодня, поэтому частый цикл ему не вредит: лишний
                // вызов стоит одного запроса к базе, а не тысячи к API.
                using var scope = scopeFactory.CreateScope();
                var harvest = scope.ServiceProvider.GetRequiredService<HarvestTopPlayersUseCase>();
                var result = await harvest.ExecuteAsync(ct: stoppingToken);
                LogTopHarvest(result);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Top players harvest failed");
            }

            if (await BattleSyncDueAsync(stoppingToken))
            {
                try
                {
                    // Отметки «уже отправлено» старше двух недель. При старте их тоже чистим,
                    // но воркер может жить неделями без рестарта.
                    using var scope = scopeFactory.CreateScope();
                    var log = scope.ServiceProvider.GetRequiredService<ISentNotificationRepository>();
                    await log.PurgeOlderThanAsync(DateTime.UtcNow - KeyHistory, stoppingToken);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Sent-notification purge failed");
                }

                try
                {
                    // Бои привязанных игроков для личного разбора
                    using var scope = scopeFactory.CreateScope();
                    var collect = scope.ServiceProvider.GetRequiredService<CollectPlayerBattlesUseCase>();
                    var s = await collect.SyncAllAsync(stoppingToken);
                    logger.LogInformation(
                        "Player battles synced: {Players} players, {Added} new, {Failed} failed, {Purged} purged",
                        s.Players, s.Added, s.Failed, s.Purged);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Player battles sync failed");
                }

                try
                {
                    // Знакомство с тильт-типом - тем, у кого он только что стал известен.
                    // Небольшими порциями: это не рассылка, а по сообщению тому, кто готов.
                    using var scope = scopeFactory.CreateScope();
                    var intro = scope.ServiceProvider.GetRequiredService<TiltIntroUseCase>();
                    var sent = await intro.ExecuteAsync(15, stoppingToken);
                    if (sent > 0) logger.LogInformation("Tilt intro sent to {Count} players", sent);

                    var reminder = scope.ServiceProvider.GetRequiredService<PlusReminderUseCase>();
                    var reminded = await reminder.ExecuteAsync(stoppingToken);
                    if (reminded > 0) logger.LogInformation("Plus ending reminders: {Count}", reminded);

                    // Опрос «что добавить» - покупателям и самым активным, раз на человека
                    var feedback = scope.ServiceProvider.GetRequiredService<FeedbackUseCase>();
                    var polled = await feedback.AskTickAsync(stoppingToken);
                    if (polled > 0) logger.LogInformation("Feedback asks sent: {Count}", polled);

                    // Лидерам кланов без чата - «добавь бота в чат» (раз в неделю, не больше трёх раз)
                    var connect = scope.ServiceProvider.GetRequiredService<ChatConnectReminderUseCase>();
                    var asked = await connect.ExecuteAsync(stoppingToken);
                    if (asked > 0) logger.LogInformation("Chat-connect reminders: {Count}", asked);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Tilt intro / Plus reminders failed");
                }
            }

        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private const string BattleSyncKey = "worker.battlesync.last";

    /// <summary>
    /// Пора ли трёхчасовой проход. Время прохода - и в памяти, и в базе: только в памяти
    /// оно терялось при каждом рестарте, и каждый запуск воркера заново читал журналы
    /// всех привязанных игроков.
    /// </summary>
    private async Task<bool> BattleSyncDueAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (now - _lastBattleSyncUtc < BattleSyncInterval) return false;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<IServiceSettingRepository>();
            if (_lastBattleSyncUtc == DateTime.MinValue
                && DateTime.TryParse(await settings.GetAsync(BattleSyncKey, ct), null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var stored))
            {
                _lastBattleSyncUtc = stored;
                if (now - stored < BattleSyncInterval) return false;
            }
            await settings.SetAsync(BattleSyncKey, now.ToString("O"), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Battle sync time not persisted");
        }
        _lastBattleSyncUtc = now;
        return true;
    }

    /// <summary>
    /// «Последний звонок» за ~30 минут до конца военного дня. Время конца у каждого клана
    /// своё (глава задаёт в настройках), поэтому проверяем часто — каждые 10 минут — и
    /// SendFinalCallUseCase сам решает, для каких кланов сейчас окно «за 30 минут до конца».
    /// Дедуп по дню не даёт слать дважды.
    /// </summary>
    private async Task RunFinalCallLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SnapshotInterval); // те же 10 минут
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var finalCall = scope.ServiceProvider.GetRequiredService<SendFinalCallUseCase>();
                var sent = await finalCall.ExecuteAsync(_finalCallKeys, stoppingToken);
                await PersistKeysAsync(KindFinalCall, _finalCallKeys, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent {Count} final-call alerts", sent);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Final call alert failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
