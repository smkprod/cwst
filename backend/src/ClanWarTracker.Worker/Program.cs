using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Infrastructure;
using ClanWarTracker.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<WarForecastService>();
builder.Services.AddScoped<GetClanStatusUseCase>();
builder.Services.AddScoped<WarWidgetUseCase>();
builder.Services.AddScoped<GetPlayerStatsUseCase>();
builder.Services.AddScoped<GetSeasonStatsUseCase>();
builder.Services.AddScoped<CaptureWarSnapshotsUseCase>();
builder.Services.AddScoped<CaptureWarBattlesUseCase>();
builder.Services.AddScoped<SendRemindersUseCase>();
builder.Services.AddScoped<SendDailyReportUseCase>();
builder.Services.AddScoped<SendFinalCallUseCase>();
builder.Services.AddScoped<SendWarStartUseCase>();
builder.Services.AddScoped<SendSmartAlertUseCase>();
builder.Services.AddScoped<SendLeaderBriefingUseCase>();
builder.Services.AddScoped<SendPerfectDayUseCase>();
builder.Services.AddScoped<HarvestTopPlayersUseCase>();
builder.Services.AddScoped<CollectPlayerBattlesUseCase>();
builder.Services.AddScoped<TournamentBracketService>();
builder.Services.AddScoped<TournamentNotifier>();
builder.Services.AddScoped<AutoResolveTournamentMatchesUseCase>();
// Темп опроса — синглтон: он и есть память между проходами, в scope он обнулялся бы
// каждые двадцать секунд, и никакой адаптивности не получилось бы.
builder.Services.AddSingleton<TournamentPollState>();
builder.Services.AddScoped<SendRespectDigestUseCase>();
// Дневные итоги: утренний дайджест в личку и вечерние итоги клана в чат
builder.Services.AddScoped<SendMorningDigestUseCase>();
builder.Services.AddScoped<SendClanDayRecapUseCase>();
builder.Services.AddScoped<NudgePlayersUseCase>();
builder.Services.AddScoped<WarPepTalkUseCase>();
builder.Services.AddScoped<InviteUnlinkedUseCase>();
builder.Services.AddScoped<ChatConnectReminderUseCase>();
builder.Services.AddScoped<LinkPlayerUseCase>();
builder.Services.AddScoped<BindPlayerUseCase>();
builder.Services.AddScoped<SetupClanUseCase>();
// Оплата спонсорства звёздами: подтверждение и выдача приходят боту, то есть сюда
builder.Services.AddScoped<ProcessSponsorPaymentUseCase>();
builder.Services.AddScoped<PlusAccess>();
builder.Services.AddScoped<ProcessPlusPaymentUseCase>();
builder.Services.AddScoped<BattleTrackerUseCase>();
builder.Services.AddScoped<ChallengeUseCase>();
builder.Services.AddScoped<DailyQuestsUseCase>();
builder.Services.AddScoped<JarPaymentUseCase>();
builder.Services.AddScoped<ClanChallengeUseCase>();
builder.Services.AddScoped<OwnerBroadcastUseCase>();
builder.Services.AddScoped<ScheduledBroadcastUseCase>();
builder.Services.AddScoped<GetClanDisciplineUseCase>();
builder.Services.AddScoped<DeckBuilderUseCase>();
builder.Services.AddScoped<WarPrepUseCase>();
builder.Services.AddScoped<FeedbackUseCase>();
builder.Services.AddScoped<ChannelUseCase>();
builder.Services.AddScoped<ChannelAiUseCase>();
builder.Services.AddScoped<ChannelColumnUseCase>();
builder.Services.AddScoped<GetOwnerDashboardUseCase>();
builder.Services.AddScoped<GetTopMetaUseCase>();
builder.Services.AddScoped<MetaAnalystUseCase>();
builder.Services.AddScoped<CardKnowledgeUseCase>();
builder.Services.AddScoped<DuelUseCase>();
builder.Services.AddScoped<TiltWatchUseCase>();
builder.Services.AddScoped<TiltActionsUseCase>();
builder.Services.AddScoped<TrackerActionsUseCase>();
builder.Services.AddScoped<TiltIntroUseCase>();
builder.Services.AddScoped<PlusReminderUseCase>();
builder.Services.AddScoped<GetMetaDecksUseCase>();
builder.Services.AddScoped<GetBattleAnalysisUseCase>();
// Откуда пришёл человек (реклама, реферал) — пишется при /start
builder.Services.AddScoped<TrackStartUseCase>();

builder.Services.AddHostedService<WarCheckWorker>();
builder.Services.AddHostedService<BotUpdateHandler>();

var host = builder.Build();

// Какая БД используется — видно сразу в логах (диагностика DATABASE_URL на Render)
{
    var dbUrl = builder.Configuration["DATABASE_URL"]?.Trim();
    var dbInfo = string.IsNullOrEmpty(dbUrl)
        ? "SQLite (DATABASE_URL не задан — на Render это ошибка конфигурации!)"
        : $"PostgreSQL, host={(Uri.TryCreate(dbUrl, UriKind.Absolute, out var u) ? u.Host : "не удалось разобрать URL")}";
    host.Services.GetRequiredService<ILogger<Program>>().LogInformation("=== DATABASE: {Db} ===", dbInfo);
}

// Воркер тоже создаёт схему БД: на хостинге он может стартовать раньше API
await DependencyInjection.InitDatabaseAsync(host.Services);

// Спонсорство, записанное не в ту строку игрока (тег не уникален, а выдача искала
// по нему без порядка), переносится на его настоящую строку. Только здесь, не в
// API: два параллельных прохода прибавили бы одни и те же дни дважды.
try
{
    var moved = await DependencyInjection.RepairMisplacedSponsorshipAsync(host.Services);
    var log = host.Services.GetRequiredService<ILogger<Program>>();
    foreach (var line in moved) log.LogWarning("Sponsorship repaired: {Line}", line);
}
catch (Exception ex)
{
    // Починка не должна мешать запуску: без неё бот работает, как работал
    host.Services.GetRequiredService<ILogger<Program>>().LogError(ex, "Sponsorship repair failed");
}

// Логируем outbound IP — нужно для настройки токена Clash Royale API
try
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    var ip = await http.GetStringAsync("https://api.ipify.org");
    host.Services.GetRequiredService<ILogger<Program>>()
        .LogInformation("=== OUTBOUND IP: {Ip} (добавь в токен CR API на developer.clashroyale.com) ===", ip.Trim());
}
catch { /* не критично */ }

// Разрешённые IP внутри токена CR (JWT payload) — сверить с OUTBOUND IP выше
try
{
    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    var crToken = DependencyInjection.CleanToken(builder.Configuration["CLASH_ROYALE_API_TOKEN"])
                  ?? DependencyInjection.CleanToken(builder.Configuration["ClashRoyale:ApiToken"]);
    if (crToken is null)
    {
        logger.LogWarning("=== CR TOKEN: не задан вообще! ===");
    }
    else
    {
        var payload = crToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var json = System.Text.Json.JsonDocument.Parse(Convert.FromBase64String(payload));
        var cidrs = json.RootElement.GetProperty("limits").EnumerateArray()
            .Where(l => l.TryGetProperty("cidrs", out _))
            .SelectMany(l => l.GetProperty("cidrs").EnumerateArray().Select(c => c.GetString()))
            .ToList();
        logger.LogInformation("=== CR TOKEN: разрешённые IP: {Cidrs} — должны совпадать с OUTBOUND IP ===",
            string.Join(", ", cidrs));
    }
}
catch (Exception ex)
{
    host.Services.GetRequiredService<ILogger<Program>>()
        .LogWarning("Не удалось разобрать токен CR: {Error}", ex.Message);
}

host.Run();
