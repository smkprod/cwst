using System.Threading.RateLimiting;
using ClanWarTracker.Api.Auth;
using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<WarForecastService>();
builder.Services.AddScoped<GetClanStatusUseCase>();
// Рисовалка держит загруженные шрифты и кэш иконок — одна на приложение.
// HttpClientFactory нужен ей, чтобы качать арты карт с CDN игры.
builder.Services.AddHttpClient();
builder.Services.AddSingleton<ClanWarTracker.Api.Rendering.CardRenderer>();
builder.Services.AddScoped<GetClanDisciplineUseCase>();
builder.Services.AddScoped<GetTopMetaUseCase>();
builder.Services.AddScoped<GetTopPlayersUseCase>();
builder.Services.AddScoped<GetTopPlayerDetailUseCase>();
builder.Services.AddScoped<GetHallOfFameUseCase>();
builder.Services.AddScoped<GetClanPageUseCase>();
builder.Services.AddScoped<GetPlayerPageUseCase>();
builder.Services.AddScoped<SetClanPageUseCase>();
builder.Services.AddScoped<GetCampaignFunnelUseCase>();
builder.Services.AddScoped<SendClanMessageUseCase>();
builder.Services.AddScoped<AnnounceAchievementUseCase>();
// Сбор снимка топа живёт в воркере, но владельцу нужна ручка, чтобы запустить его
// руками и сразу увидеть причину, когда снимок не собирается.
builder.Services.AddScoped<HarvestTopPlayersUseCase>();
builder.Services.AddScoped<CollectPlayerBattlesUseCase>();
builder.Services.AddScoped<GetMetaDecksUseCase>();
builder.Services.AddScoped<GetBattleAnalysisUseCase>();
builder.Services.AddScoped<GetPlayerSheetUseCase>();
builder.Services.AddScoped<PlusAccess>();
builder.Services.AddScoped<RevokePurchaseUseCase>();
builder.Services.AddScoped<GetTiltProfileUseCase>();
builder.Services.AddScoped<TrackerActionsUseCase>();
builder.Services.AddScoped<ChallengeUseCase>();
builder.Services.AddScoped<DailyQuestsUseCase>();
builder.Services.AddScoped<JarPaymentUseCase>();
builder.Services.AddScoped<ClanProspectsUseCase>();
builder.Services.AddScoped<WrappedUseCase>();
builder.Services.AddScoped<AdventUseCase>();
builder.Services.AddScoped<ClanFunUseCase>();
builder.Services.AddScoped<ClanChallengeUseCase>();
builder.Services.AddScoped<PlayerAccountsUseCase>();
builder.Services.AddScoped<PlayerLadderUseCase>();
builder.Services.AddScoped<ScheduledBroadcastUseCase>();
builder.Services.AddScoped<WarPrepUseCase>();
builder.Services.AddScoped<FeedbackUseCase>();
builder.Services.AddScoped<GetPlayerDashboardUseCase>();
builder.Services.AddScoped<PurchaseFunnel>();
builder.Services.AddScoped<ChannelUseCase>();
builder.Services.AddScoped<ChannelAiUseCase>();
builder.Services.AddScoped<ChannelColumnUseCase>();
builder.Services.AddScoped<DeckBuilderUseCase>();
builder.Services.AddScoped<MetaAnalystUseCase>();
builder.Services.AddScoped<CardKnowledgeUseCase>();
builder.Services.AddScoped<DuelUseCase>();
builder.Services.AddScoped<StudioUseCase>();
builder.Services.AddScoped<GetMatchHistoryUseCase>();
builder.Services.AddScoped<GetMatchReportUseCase>();
builder.Services.AddScoped<GetRaceScoutUseCase>();
builder.Services.AddScoped<GetScoutPlusUseCase>();
builder.Services.AddScoped<GetClanHqUseCase>();
builder.Services.AddScoped<ClanAiUseCase>();
builder.Services.AddScoped<GetPlayerStatsUseCase>();
builder.Services.AddScoped<GetClanHistoryUseCase>();
builder.Services.AddScoped<GetSeasonStatsUseCase>();
builder.Services.AddScoped<GetSeasonBreakdownUseCase>();
builder.Services.AddScoped<GetSeasonArchiveUseCase>();
builder.Services.AddScoped<GetGlobalTopUseCase>();
builder.Services.AddScoped<GetAchievementsUseCase>();
builder.Services.AddScoped<GetWhatsNewUseCase>();
builder.Services.AddScoped<GiveRespectUseCase>();
builder.Services.AddScoped<SuggestDecksUseCase>();
builder.Services.AddScoped<NudgePlayersUseCase>();
builder.Services.AddScoped<WarPepTalkUseCase>();
builder.Services.AddScoped<InviteUnlinkedUseCase>();
builder.Services.AddScoped<OwnerBroadcastUseCase>();
builder.Services.AddScoped<GetOwnerDashboardUseCase>();
builder.Services.AddScoped<GetEngagementUseCase>();
builder.Services.AddScoped<GetOwnerClanDetailUseCase>();
builder.Services.AddScoped<LinkPlayerUseCase>();
builder.Services.AddScoped<SetupClanUseCase>();
builder.Services.AddScoped<TournamentBracketService>();
builder.Services.AddScoped<TournamentNotifier>();
builder.Services.AddScoped<RemoveTournamentParticipantUseCase>();
builder.Services.AddScoped<CreateTournamentUseCase>();
builder.Services.AddScoped<JoinTournamentUseCase>();
builder.Services.AddScoped<LeaveTournamentUseCase>();
builder.Services.AddScoped<UpdateTournamentUseCase>();
builder.Services.AddScoped<GenerateTournamentBracketUseCase>();
builder.Services.AddScoped<StartTournamentUseCase>();
builder.Services.AddScoped<SetTournamentMatchResultUseCase>();
builder.Services.AddScoped<FinishTournamentUseCase>();
builder.Services.AddScoped<CancelTournamentUseCase>();
builder.Services.AddScoped<GetTournamentUseCase>();
builder.Services.AddScoped<GetTournamentListUseCase>();
builder.Services.AddScoped<GetPlayerTournamentHistoryUseCase>();
builder.Services.AddScoped<GameTournamentService>();
builder.Services.AddControllers();

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration["Frontend:Origin"] ?? "http://localhost:5173")
    .AllowAnyHeader()
    .AllowAnyMethod()));

// Rate limiting: один пользователь не должен иметь возможность завалить
// общий токен Clash Royale API запросами по произвольным тегам.
// Партиция по проверенному TelegramUserId (фолбэк на IP). Окно: 120 запросов/мин —
// намного выше легитимной нагрузки (Mini App опрашивает /my/status раз в минуту),
// но останавливает перебор тегов. Не-/api пути (статика) не лимитируются.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        if (!ctx.Request.Path.StartsWithSegments("/api"))
            return RateLimitPartition.GetNoLimiter("static");

        var key = ctx.Items.TryGetValue("TelegramUserId", out var uid) && uid is long id
            ? $"user:{id}"
            : $"ip:{ClientIp(ctx)}";

        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });
    });
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "rate_limited", message = "Слишком много запросов — подожди немного" }, token);
    };
});

var app = builder.Build();

// Схема БД при старте: SQLite — миграции, PostgreSQL (Render) — EnsureCreated, с ретраями
await DependencyInjection.InitDatabaseAsync(app.Services);

// Логируем outbound IP — нужно для настройки токена Clash Royale API
try
{
    using var ipHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    var ip = await ipHttp.GetStringAsync("https://api.ipify.org");
    app.Services.GetRequiredService<ILogger<Program>>()
        .LogInformation("=== OUTBOUND IP: {Ip} (добавь в токен CR API на developer.clashroyale.com) ===", ip.Trim());
}
catch { /* не критично */ }

app.UseCors();
app.UseMiddleware<TelegramAuthMiddleware>();
// После auth — чтобы партиция лимитера видела проверенный TelegramUserId в ctx.Items
app.UseRateLimiter();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Кэширование статики: WebView Телеграма агрессивно кэширует index.html и после
// деплоя продолжает грузить старый JS-бандл. index.html — всегда перепроверять;
// /assets/* безопасно кэшировать навсегда (имена файлов содержат хэш содержимого).
var staticFiles = new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.CacheControl =
            ctx.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                ? "no-cache, no-store, must-revalidate"
                : "public, max-age=31536000, immutable";
    }
};

app.UseDefaultFiles(); // Ищет index.html в папке wwwroot по умолчанию
app.UseStaticFiles(staticFiles);

// Любой нефайловый путь (роуты React) → index.html
app.MapFallbackToFile("index.html", staticFiles);

app.Run();

// Адрес клиента для лимитера. API наружу не открыт - к нему ходит только Caddy, а Caddy
// без trusted_proxies не верит пришедшему X-Forwarded-For и пишет туда настоящий адрес.
// Без этого все анонимные запросы (картинки, оверлеи) делили один лимит на IP Caddy, и
// один любопытный оставлял Telegram без превью.
static string ClientIp(HttpContext ctx)
{
    var forwarded = ctx.Request.Headers["X-Forwarded-For"].ToString();
    var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
    return string.IsNullOrEmpty(last) ? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown" : last;
}
