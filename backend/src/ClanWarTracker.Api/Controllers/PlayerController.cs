using ClanWarTracker.Application.DTOs;
using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Enums;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace ClanWarTracker.Api.Controllers;

[ApiController]
[Route("api/players")]
public class PlayerController(
    IPlayerRepository players,
    IClanRepository clans,
    IWarSnapshotRepository snapshots,
    IRaceLogRepository raceLog,
    IClashRoyaleApi crApi,
    GetPlayerStatsUseCase getStats,
    GetGlobalTopUseCase getGlobalTop,
    GetPlayerTournamentHistoryUseCase getTournamentHistory,
    GetAchievementsUseCase getAchievements,
    GetWhatsNewUseCase getWhatsNew,
    GiveRespectUseCase giveRespect,
    SuggestDecksUseCase suggestDecks,
    LinkPlayerUseCase linkPlayer,
    AnnounceAchievementUseCase announceAchievement,
    PlusAccess plusAccess,
    IServiceSettingRepository settings,
    IRespectRepository respects,
    GetBattleAnalysisUseCase battleAnalysis,
    GetPlayerDashboardUseCase dashboard,
    GetPlayerSheetUseCase playerSheet,
    GetMatchHistoryUseCase matchHistory,
    GetMatchReportUseCase matchReport,
    TrackerActionsUseCase trackerActions,
    IPlayerAlertPrefsRepository alertPrefs) : ControllerBase
{
    /// <summary>
    /// POST /api/players/me/dm-allowed — человек разрешил боту писать в личку (окно
    /// Telegram в приложении). Снимаем отметку «не доходит»: после неё бот молчал бы
    /// до первого сообщения человека боту, хотя писать ему уже можно.
    /// </summary>
    [HttpPost("me/dm-allowed")]
    public async Task<IActionResult> DmAllowed(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var prefs = await alertPrefs.GetOrCreateAsync(userId, ct);
        if (prefs.DmBlocked)
        {
            prefs.DmBlocked = false;
            await alertPrefs.SaveChangesAsync(ct);
        }
        return Ok(new { ok = true });
    }

    public record TrackerRequest(bool Enabled, int? Tz, string? Lang);

    /// <summary>GET /api/players/{tag}/sheet — единая карточка игрока для любого экрана.</summary>
    [HttpGet("{tag}/sheet")]
    public async Task<IActionResult> Sheet(string tag, CancellationToken ct)
    {
        var playerTag = "#" + tag.TrimStart('#').ToUpperInvariant();
        PlayerSheetDto? dto;
        try { dto = await playerSheet.ExecuteAsync(playerTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
        return dto is null ? NotFound(new { error = "player_not_found" }) : Ok(dto);
    }

    /// <summary>
    /// GET /api/players/me/dashboard?tz=180 — профиль-дашборд: кубки, счёт, серии,
    /// последние бои, режимы, колода, карты и выводы «что исправить». tz - минуты к UTC.
    /// </summary>
    [HttpGet("me/dashboard")]
    public async Task<IActionResult> MyDashboard([FromQuery] int tz = 180, CancellationToken ct = default)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var dto = await dashboard.ExecuteAsync(userId, Math.Clamp(tz, -720, 840), ct);
        return dto is null ? NotFound(new { error = "player_not_linked" }) : Ok(dto);
    }

    /// <summary>
    /// GET /api/players/me/battles?tz=180 — личный разбор боёв.
    /// tz — смещение местного времени от UTC в минутах: «вечером» считается по
    /// часам игрока, а не сервера.
    /// </summary>
    [HttpGet("me/battles")]
    public async Task<IActionResult> MyBattles([FromQuery] int tz = 0, [FromQuery] string? lang = null,
        CancellationToken ct = default)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var dto = await battleAnalysis.ExecuteAsync(userId, Math.Clamp(tz, -720, 840), ct, lang);
        return dto is null ? NotFound(new { error = "player_not_linked" }) : Ok(dto);
    }

    /// <summary>
    /// GET /api/players/me/matches?before=&amp;result=all|win|loss&amp;mode=all|ladder|pol|war|other&amp;arch=&amp;lang=
    /// — история боёв заходами. Без Плюса 7 дней, с Плюсом 30.
    /// </summary>
    [HttpGet("me/matches")]
    public async Task<IActionResult> MyMatches(
        [FromQuery] DateTime? before = null, [FromQuery] string? result = null, [FromQuery] string? mode = null,
        [FromQuery] string? arch = null, [FromQuery] string? lang = null, [FromQuery] int? tz = null,
        CancellationToken ct = default)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var cursor = before is DateTime b ? DateTime.SpecifyKind(b.ToUniversalTime(), DateTimeKind.Utc) : (DateTime?)null;
        var dto = await matchHistory.ExecuteAsync(userId, cursor, result, mode, arch, lang, ct,
            Math.Clamp(tz ?? 180, -720, 840));
        return dto is null ? NotFound(new { error = "player_not_linked" }) : Ok(dto);
    }

    /// <summary>GET /api/players/me/matches/{id}?lang= — полный отчёт об одном бое.</summary>
    [HttpGet("me/matches/{id:int}")]
    public async Task<IActionResult> MyMatch(int id, [FromQuery] string? lang = null, CancellationToken ct = default)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var (outcome, dto) = await matchReport.ExecuteAsync(userId, id, lang, ct);
        return outcome switch
        {
            GetMatchReportUseCase.Outcome.Ok => Ok(dto),
            GetMatchReportUseCase.Outcome.NotLinked => NotFound(new { error = "player_not_linked" }),
            GetMatchReportUseCase.Outcome.Locked => StatusCode(403, new { error = "plus_required" }),
            _ => NotFound(new { error = "match_not_found" }),
        };
    }

    /// <summary>GET /api/players/me/tracker — включён ли трекер боёв.</summary>
    [HttpGet("me/tracker")]
    public async Task<IActionResult> MyTracker(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var s = await trackerActions.GetAsync(userId, ct);
        return Ok(new TrackerStateDto(s.Available, s.Enabled, s.DmBlocked, s.MutedToday));
    }

    /// <summary>
    /// POST /api/players/me/tracker — включить или выключить. Body: { enabled, tz?, lang? }.
    /// Не платное: трекер - для всех, Плюс только добавляет строки в разбор.
    /// </summary>
    [HttpPost("me/tracker")]
    public async Task<IActionResult> SetMyTracker([FromBody] TrackerRequest req, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var s = await trackerActions.SetAsync(userId, req.Enabled, req.Tz, req.Lang, notify: true, ct);
        if (s is null) return NotFound(new { error = "player_not_linked" });
        if (req.Enabled && !s.Available) return StatusCode(403, new { error = "tracker_closed" });
        return Ok(new TrackerStateDto(s.Available, s.Enabled, s.DmBlocked, s.MutedToday));
    }

    /// <summary>
    /// GET /api/players/{tag}/decks — какие колоды меты игрок может собрать из своей
    /// коллекции и до каких не хватает пары карт.
    /// </summary>
    [HttpGet("{tag}/decks")]
    public async Task<IActionResult> Decks(string tag, CancellationToken ct)
    {
        var playerTag = "#" + tag.TrimStart('#').ToUpperInvariant();

        DeckSuggestionsDto? result;
        try { result = await suggestDecks.ExecuteAsync(playerTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }

        return result is null
            ? NotFound(new { error = "player_not_found", message = "Игрок не найден" })
            : Ok(result);
    }

    /// <summary>
    /// GET /api/players/top — глобальный топ игроков, привязавших аккаунт к боту,
    /// по всем кланам сервиса (слава за последние недели).
    /// </summary>
    [HttpGet("top")]
    public async Task<IActionResult> GlobalTop(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        return Ok(await getGlobalTop.ExecuteAsync(userId, ct));
    }

    /// <summary>GET /api/players/me — текущий привязанный игрок.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        return player is null
            ? NotFound(new { error = "player_not_linked" })
            : Ok(new { player.PlayerTag, player.Name, AvatarKey = Avatars.Normalize(player.AvatarKey) });
    }

    public record LinkRequest(string Tag);
    public record AvatarRequest(string? Key);

    /// <summary>GET /api/players/{tag}/ladder — Путь легенд: место в мире и сколько рейтинга до топ-1000…топ-1.</summary>
    [HttpGet("{tag}/ladder")]
    public async Task<IActionResult> Ladder(string tag, CancellationToken ct)
    {
        var r = await HttpContext.RequestServices.GetRequiredService<PlayerLadderUseCase>()
            .ExecuteAsync("#" + tag.TrimStart('#').ToUpperInvariant(), ct);
        return r is null ? NotFound(new { error = "player_not_found" }) : Ok(r);
    }
    public record AccountRequest(string Tag);

    /// <summary>GET /api/players/me/accounts — сохранённые аккаунты (основной и твинки), активный первым.</summary>
    [HttpGet("me/accounts")]
    public async Task<IActionResult> GetAccounts(CancellationToken ct) =>
        Ok(await HttpContext.RequestServices.GetRequiredService<PlayerAccountsUseCase>()
            .ListAsync((long)HttpContext.Items["TelegramUserId"]!, ct));

    /// <summary>POST /api/players/me/accounts — сохранить твинк по тегу.</summary>
    [HttpPost("me/accounts")]
    public async Task<IActionResult> AddAccount([FromBody] AccountRequest req, CancellationToken ct)
    {
        var (outcome, list) = await HttpContext.RequestServices.GetRequiredService<PlayerAccountsUseCase>()
            .AddAsync((long)HttpContext.Items["TelegramUserId"]!, req.Tag ?? "", ct);
        return AccountsResult(outcome, list);
    }

    /// <summary>POST /api/players/me/accounts/switch — переключиться на сохранённый аккаунт.</summary>
    [HttpPost("me/accounts/switch")]
    public async Task<IActionResult> SwitchAccount([FromBody] AccountRequest req, CancellationToken ct)
    {
        var (outcome, list) = await HttpContext.RequestServices.GetRequiredService<PlayerAccountsUseCase>()
            .SwitchAsync((long)HttpContext.Items["TelegramUserId"]!, req.Tag ?? "", ct);
        return AccountsResult(outcome, list);
    }

    /// <summary>POST /api/players/me/accounts/remove — убрать твинк из списка (активный убрать нельзя).</summary>
    [HttpPost("me/accounts/remove")]
    public async Task<IActionResult> RemoveAccount([FromBody] AccountRequest req, CancellationToken ct)
    {
        var (outcome, list) = await HttpContext.RequestServices.GetRequiredService<PlayerAccountsUseCase>()
            .RemoveAsync((long)HttpContext.Items["TelegramUserId"]!, req.Tag ?? "", ct);
        return AccountsResult(outcome, list);
    }

    private IActionResult AccountsResult(PlayerAccountsUseCase.Outcome outcome, object list) => outcome switch
    {
        PlayerAccountsUseCase.Outcome.Ok => Ok(list),
        PlayerAccountsUseCase.Outcome.Limit => Conflict(new { error = "accounts_limit" }),
        PlayerAccountsUseCase.Outcome.Active => Conflict(new { error = "account_active" }),
        _ => NotFound(new { error = "player_not_found" }),
    };

    /// <summary>POST /api/players/me/avatar — выбрать аватар из набора; { key: null } - убрать.</summary>
    [HttpPost("me/avatar")]
    public async Task<IActionResult> SetAvatar([FromBody] AvatarRequest req, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        if (player is null) return NotFound(new { error = "player_not_linked" });
        var key = Avatars.Normalize(req.Key);
        if (key is null && !string.IsNullOrWhiteSpace(req.Key)) return BadRequest(new { error = "unknown_avatar" });
        player.AvatarKey = key;
        await players.SaveChangesAsync(ct);
        return Ok(new { avatarKey = key });
    }

    /// <summary>
    /// POST /api/players/me/link — привязать себя, не выходя из приложения.
    ///
    /// Раньше привязаться можно было только командой /link в чате, а приложение
    /// показывало эту команду картинкой и отправляло человека её набирать. Половина
    /// на этом и заканчивала: открыл, увидел непонятное, закрыл.
    ///
    /// Клан здесь не передаём: вызов идёт из приложения, а не из группы, и определить
    /// по нему конкретную беседу нельзя. Клан подтянется сам, когда игрок окажется
    /// в составе подключённого клана.
    /// </summary>
    [HttpPost("me/link")]
    public async Task<IActionResult> LinkMe([FromBody] LinkRequest req, CancellationToken ct)
    {
        var tag = req.Tag?.Trim();
        if (string.IsNullOrWhiteSpace(tag)) return BadRequest(new { error = "empty_tag" });

        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var name = await linkPlayer.ExecuteAsync(userId, tag, chatId: null, ct: ct);

        return name is null
            ? NotFound(new { error = "player_not_found" })
            : Ok(new { playerTag = LinkPlayerUseCase.Normalize(tag), name });
    }

    public record ShowcaseRequest(string? Key);
    /// <param name="Scope">«player» — свой фон, «clan» — фон своему клану.</param>
    public record BackgroundRequest(string? Key, string? Scope);

    /// <summary>
    /// POST /api/players/me/showcase — выставить значок напоказ. Body: { key } или { key: null }.
    ///
    /// Проверяем по настоящей витрине наград: выставить можно только добытое.
    /// Уровень записываем снимком — состав клана читается при каждом открытии
    /// приложения, и пересчитывать полгода снимков на каждого там нельзя.
    /// </summary>
    [HttpPost("me/showcase")]
    public async Task<IActionResult> SetShowcase([FromBody] ShowcaseRequest req, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        if (player is null) return NotFound(new { error = "player_not_linked" });

        if (string.IsNullOrWhiteSpace(req.Key))
        {
            player.ShowcaseBadgeKey = null;
            player.ShowcaseBadgeLevel = 0;
            await players.SaveChangesAsync(ct);
            return Ok(new { key = (string?)null, level = 0 });
        }

        if (player.ClanId is null) return NotFound(new { error = "clan_not_found" });

        var earned = await getAchievements.ExecuteAsync(player.ClanId.Value, player.PlayerTag, ct);
        var badge = earned.Badges.FirstOrDefault(b => b.Key == req.Key && b.Level > 0);
        if (badge is null) return BadRequest(new { error = "badge_not_earned" });

        player.ShowcaseBadgeKey = badge.Key;
        player.ShowcaseBadgeLevel = badge.Level;
        await players.SaveChangesAsync(ct);
        return Ok(new { key = badge.Key, level = badge.Level });
    }

    /// <summary>
    /// POST /api/players/me/background — выбрать фон. Свой фон - с Плюсом (или у
    /// спонсора), фон клана - только спонсору: оформление клана и есть клановый тариф.
    /// </summary>
    [HttpPost("me/background")]
    public async Task<IActionResult> SetBackground([FromBody] BackgroundRequest req, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        if (player is null) return NotFound(new { error = "player_not_linked" });
        var forClan = string.Equals(req.Scope, "clan", StringComparison.OrdinalIgnoreCase);
        var sponsor = player.IsSponsor(DateTime.UtcNow);
        if (forClan && !sponsor) return StatusCode(403, new { error = "not_sponsor" });
        if (!forClan && !sponsor && !(await plusAccess.GetAsync(userId, ct)).Active) return StatusCode(403, new { error = "not_plus" });

        // Пустой ключ — сознательный отказ от фона, а не ошибка.
        if (string.IsNullOrWhiteSpace(req.Key))
        {
            if (forClan) player.SponsorClanBackgroundKey = null;
            else player.SponsorBackgroundKey = null;
            await players.SaveChangesAsync(ct);
            await HallCache.BumpAsync(settings, ct);
            return Ok(new { key = (string?)null, scope = forClan ? "clan" : "player" });
        }

        // Наборы не взаимозаменяемы: широкая арена в блоке клана обрезается по краям,
        // а вертикальное королевство в строке игрока показывает кусок неба.
        var ok = forClan
            ? SponsorBackground.IsClanBackground(req.Key)
            : SponsorBackground.IsPlayerBackground(req.Key);
        if (!ok) return BadRequest(new { error = "unknown_background" });

        if (forClan)
        {
            if (player.ClanId is null) return NotFound(new { error = "clan_not_found" });
            player.SponsorClanBackgroundKey = req.Key;
        }
        else
        {
            player.SponsorBackgroundKey = req.Key;
        }

        await players.SaveChangesAsync(ct);
        // Спонсор выбрал фон и сразу идёт смотреть на Аллею - пятиминутный кэш
        // показал бы ему старый.
        await HallCache.BumpAsync(settings, ct);
        return Ok(new { key = req.Key, scope = forClan ? "clan" : "player" });
    }

    /// <summary>GET /api/players/me/stats — детальная статистика по текущему игроку.</summary>
    [HttpGet("me/stats")]
    public async Task<IActionResult> MyStats(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var stats = await getStats.ExecuteAsync(userId, ct);
        if (stats is null)
        {
            // Различаем "не привязан" и "не нашли в текущей войне"
            var player = await players.GetByTelegramIdAsync(userId, ct);
            return player is null
                ? NotFound(new { error = "player_not_linked" })
                : NotFound(new { error = "not_in_current_war", message = "Игрока нет в текущем составе войны" });
        }
        return Ok(stats);
    }

    /// <summary>
    /// GET /api/players/me/whats-new — персональная дельта с прошлого визита.
    /// ВАЖНО: вызов обновляет отметку визита, поэтому дёргается один раз при входе.
    /// </summary>
    [HttpGet("me/whats-new")]
    public async Task<IActionResult> WhatsNew(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var data = await getWhatsNew.ExecuteAsync(userId, ct);
        return data is null ? NoContent() : Ok(data);
    }

    /// <summary>POST /api/players/{tag}/respect — дать респект 👏 согильдийцу (1 в сутки).</summary>
    [HttpPost("{tag}/respect")]
    public async Task<IActionResult> GiveRespect(string tag, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var result = await giveRespect.ExecuteAsync(userId, tag, ct);
        return result.Ok
            ? Ok(new { ok = true, total = result.TargetTotal })
            : BadRequest(new { error = result.Error });
    }

    /// <summary>GET /api/players/me/respect-status — дал ли я уже респект сегодня.</summary>
    [HttpGet("me/respect-status")]
    public async Task<IActionResult> RespectStatus(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        if (player is null) return NotFound(new { error = "player_not_linked" });

        var day = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var given = await respects.GetByGiverAndDayAsync(player.PlayerTag, day, ct);
        var (total, _) = await respects.CountForPlayerAsync(player.PlayerTag, DateTime.UtcNow, ct);
        return Ok(new { givenToday = given is not null, givenToName = given?.ToName, myTotal = total });
    }

    /// <summary>
    /// GET /api/players/me/achievements — витрина наград: значки с уровнями и
    /// прогрессом до следующего (считается из накопленных снапшотов клана).
    /// </summary>
    [HttpGet("me/achievements")]
    public async Task<IActionResult> MyAchievements(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        if (player is null) return NotFound(new { error = "player_not_linked" });
        if (player.ClanId is not int clanId)
            return NotFound(new { error = "no_clan", message = "Игрок не состоит в клане бота" });

        var result = await getAchievements.ExecuteAsync(clanId, player.PlayerTag, ct);

        // Момент «открыл новую награду» существует только здесь: сравниваем уровни
        // с теми, что человек видел в прошлый раз, и тут же запоминаем новые —
        // иначе поздравление повторялось бы при каждом открытии приложения.
        var (unlocked, snapshot) = GetAchievementsUseCase.Diff(result.Badges, player.SeenAchievementsJson);
        var firstEver = player.SeenAchievementsJson is null;
        if (unlocked.Count > 0 || firstEver)
        {
            player.SeenAchievementsJson = snapshot;
            await players.SaveChangesAsync(ct);
        }

        // Новая награда игрока с Плюсом (спонсорство Плюс включает) уходит в чат клана
        // карточкой. Только платящего и только новая: это привилегия, и обесценить её
        // проще всего, объявляя в чат всё подряд. Active, а не Unlocked: при
        // выключенном платном Unlocked у всех, и чат получил бы карточки каждого.
        //
        // Не при первом заходе: у человека с историей там сразу десяток открытых
        // наград, и чат получил бы десять карточек подряд ни с того ни с сего.
        if (!firstEver && unlocked.Count > 0 && player.TelegramUserId is long tg
            && (await plusAccess.GetAsync(tg, ct)).Active)
            await announceAchievement.ExecuteAsync(player, result.Badges, unlocked, ct);

        return Ok(result with { JustUnlocked = unlocked, ShowcaseKey = player.ShowcaseBadgeKey });
    }

    /// <summary>
    /// GET /api/players/{tag}/achievements — награды ЛЮБОГО игрока своего клана.
    ///
    /// Нужен, чтобы коллекцию было видно не только у себя: смотреть на чужие значки
    /// и есть половина смысла наград. Клан берём свой — считать награды постороннему
    /// не по чему, снапшоты есть только у подключённых кланов.
    /// </summary>
    [HttpGet("{tag}/achievements")]
    public async Task<IActionResult> PlayerAchievements(string tag, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var me = await players.GetByTelegramIdAsync(userId, ct);
        if (me is null) return NotFound(new { error = "player_not_linked" });
        if (me.ClanId is not int clanId)
            return NotFound(new { error = "no_clan", message = "Игрок не состоит в клане бота" });

        return Ok(await getAchievements.ExecuteAsync(clanId, LinkPlayerUseCase.Normalize(tag), ct));
    }

    /// <summary>
    /// GET /api/players/{tag}/history — история войн игрока по неделям (tag без #).
    /// Источники: собственные снапшоты сервиса + официальный журнал войн его
    /// текущего клана (/riverracelog, до 10 недель). Полная история — на RoyaleAPI.
    /// </summary>
    [HttpGet("{tag}/history")]
    public async Task<IActionResult> History(string tag, [FromQuery] int weeks, CancellationToken ct)
    {
        var playerTag = "#" + tag.TrimStart('#').ToUpperInvariant();
        var maxWeeks = weeks is > 0 and <= 26 ? weeks : 12;
        var rows = await snapshots.GetPlayerHistoryAsync(playerTag, maxWeeks, ct);

        var merged = rows.Select(r => new PlayerWeekHistoryDto(
            SeasonId: r.Snapshot!.SeasonId,
            SectionIndex: r.Snapshot.SectionIndex,
            IsColosseum: r.Snapshot.PeriodType == "colosseum",
            ClanTag: r.Snapshot.Clan?.ClanTag ?? "",
            ClanName: r.Snapshot.Clan?.Name ?? "—",
            Fame: r.Fame,
            DecksUsed: r.DecksUsed,
            AvgFamePerAttack: r.Fame > 0 && r.DecksUsed > 0
                ? Math.Round(Math.Clamp((double)r.Fame / r.DecksUsed, 100, 250), 1)
                : 0,
            ClanAvgFamePerAttack: r.Snapshot.TotalFame > 0 && r.Snapshot.TotalDecksUsed > 0
                ? Math.Round(Math.Clamp((double)r.Snapshot.TotalFame / r.Snapshot.TotalDecksUsed, 100, 250), 1)
                : 0)).ToList();

        // Официальный журнал клана — ПРИОРИТЕТНЫЙ источник: он пофамильный и всегда полный,
        // тогда как наш снимок недели мог сняться неудачно (например, колизей с 0 славы) и
        // раньше такая «дырка» навсегда перекрывала правильные данные из API.
        // Поэтому: неделя из журнала перезаписывает нашу, а снимки остаются только для
        // недель, которых в журнале нет (он отдаёт ~10 недель и только по текущему клану).
        try
        {
            var clanTag = await crApi.GetPlayerClanTagAsync(playerTag, ct);
            if (clanTag is not null)
            {
                var log = await crApi.GetRiverRaceLogAsync(clanTag, ct);
                foreach (var w in log)
                {
                    var standing = w.Standings.FirstOrDefault(s =>
                        string.Equals(s.ClanTag, clanTag, StringComparison.OrdinalIgnoreCase));
                    var me = standing?.Participants.FirstOrDefault(p =>
                        string.Equals(p.PlayerTag, playerTag, StringComparison.OrdinalIgnoreCase));
                    if (me is null || me.Fame == 0) continue; // не участвовал — не затираем

                    var clanDecks = standing!.Participants.Sum(p => p.DecksUsed);
                    var fromLog = new PlayerWeekHistoryDto(
                        SeasonId: w.SeasonId,
                        SectionIndex: w.SectionIndex,
                        IsColosseum: w.IsColosseum,
                        ClanTag: standing.ClanTag,
                        ClanName: standing.ClanName,
                        Fame: me.Fame,
                        DecksUsed: me.DecksUsed,
                        AvgFamePerAttack: me.Fame > 0 && me.DecksUsed > 0
                            ? Math.Round(Math.Clamp((double)me.Fame / me.DecksUsed, 100, 250), 1)
                            : 0,
                        ClanAvgFamePerAttack: standing.Fame > 0 && clanDecks > 0
                            ? Math.Round(Math.Clamp((double)standing.Fame / clanDecks, 100, 250), 1)
                            : 0);

                    var existing = merged.FindIndex(m =>
                        m.SeasonId == w.SeasonId && m.SectionIndex == w.SectionIndex);
                    if (existing >= 0) merged[existing] = fromLog;
                    else merged.Add(fromLog);
                }
            }
        }
        catch { /* журнал недоступен — показываем только свои данные */ }

        // Недели в чужих кланах - из журналов гонок, где эти кланы встречались с нашими.
        // Так глава видит, как кандидат воевал в прошлых кланах. Своё (снимки и журнал
        // текущего клана) приоритетнее: из чужих берём только недели, которых нет.
        try
        {
            foreach (var r in await raceLog.GetForPlayerAsync(playerTag, 40, ct))
            {
                if (r.Fame == 0 || merged.Any(m => m.SeasonId == r.SeasonId && m.SectionIndex == r.SectionIndex)) continue;
                merged.Add(new PlayerWeekHistoryDto(
                    SeasonId: r.SeasonId,
                    SectionIndex: r.SectionIndex,
                    IsColosseum: r.IsColosseum,
                    ClanTag: r.ClanTag,
                    ClanName: r.ClanName,
                    Fame: r.Fame,
                    DecksUsed: r.DecksUsed,
                    AvgFamePerAttack: r.DecksUsed > 0 ? Math.Round(Math.Clamp((double)r.Fame / r.DecksUsed, 100, 250), 1) : 0,
                    ClanAvgFamePerAttack: r.ClanFame > 0 && r.ClanDecks > 0
                        ? Math.Round(Math.Clamp((double)r.ClanFame / r.ClanDecks, 100, 250), 1)
                        : 0));
            }
        }
        catch { /* без чужих кланов - только свои данные */ }

        var dto = new PlayerHistoryDto(
            PlayerTag: playerTag,
            RoyaleApiUrl: $"https://royaleapi.com/player/{Uri.EscapeDataString(playerTag.TrimStart('#'))}",
            Weeks: merged
                .OrderByDescending(m => m.SeasonId).ThenByDescending(m => m.SectionIndex)
                .Take(maxWeeks)
                .ToList());

        return Ok(dto);
    }

    /// <summary>GET /api/players/{tag}/tournaments — история участия игрока в турнирах Clanify.</summary>
    [HttpGet("{tag}/tournaments")]
    public async Task<IActionResult> Tournaments(string tag, CancellationToken ct)
    {
        var playerTag = "#" + tag.TrimStart('#').ToUpperInvariant();
        return Ok(await getTournamentHistory.ExecuteAsync(playerTag, ct));
    }

    /// <summary>
    /// GET /api/players/{tag}/profile — полный профиль игрока: уровень, трофеи, клан,
    /// карты и агрегированная статистика войн из официального журнала.
    /// </summary>
    [HttpGet("{tag}/profile")]
    public async Task<IActionResult> Profile(string tag, CancellationToken ct)
    {
        var playerTag = "#" + tag.TrimStart('#').ToUpperInvariant();

        var info = await crApi.GetPlayerInfoAsync(playerTag, ct);
        if (info is null) return NotFound(new { error = "player_not_found", message = "Игрок не найден" });

        // Статистика войн из журнала текущего клана
        var weeksPlayed = 0;
        var totalFame = 0;
        var totalDecks = 0;

        try
        {
            if (info.ClanTag is not null)
            {
                var log = await crApi.GetRiverRaceLogAsync(info.ClanTag, ct);
                foreach (var week in log)
                {
                    foreach (var standing in week.Standings)
                    {
                        var me = standing.Participants.FirstOrDefault(p =>
                            string.Equals(p.PlayerTag, playerTag, StringComparison.OrdinalIgnoreCase));
                        if (me is null || me.Fame == 0) continue;
                        weeksPlayed++;
                        totalFame += me.Fame;
                        totalDecks += me.DecksUsed;
                    }
                }
            }
        }
        catch { /* журнал недоступен */ }

        var avgFame = totalDecks > 0
            ? Math.Round((double)totalFame / totalDecks, 1)
            : 0;

        static PathOfLegendDto? Pol(Domain.Entities.CrPathOfLegend? p) =>
            p is null ? null : new PathOfLegendDto(p.Trophies, p.LeagueNumber, p.Rank);

        // Разбор под набор — всем: и свой профиль, и чужой при подборе в клан.
        var analysis = AnalyzePlayerService.Build(info, weeksPlayed, avgFame);

        var profileDto = new PlayerProfileDto(
            PlayerTag: info.Tag,
            Name: info.Name,
            ExpLevel: info.ExpLevel,
            Trophies: info.Trophies,
            BestTrophies: info.BestTrophies,
            ClanWarTrophies: info.ClanWarTrophies,
            ClanName: info.ClanName,
            ClanTag: info.ClanTag,
            ArenaName: info.ArenaName,
            Cards: info.Cards.Select(c => new PlayerCardDto(c.Name, c.Level, c.MaxLevel, c.IconUrl,
                c.EvolutionLevel, c.MaxEvolutionLevel, c.EvoIconUrl)).ToList(),
            WeeksPlayed: weeksPlayed,
            TotalFame: totalFame,
            AvgFamePerAttack: avgFame,
            WarDayWins: info.WarDayWins,
            BattleCount: info.BattleCount,
            ThreeCrownWins: info.ThreeCrownWins,
            CurrentWinLoseStreak: info.CurrentWinLoseStreak,
            CurrentPathOfLegend: Pol(info.CurrentPathOfLegend),
            BestPathOfLegend: Pol(info.BestPathOfLegend),
            CurrentFavouriteCard: info.CurrentFavouriteCard,
            CurrentDeck: info.CurrentDeck.Select(c => new PlayerCardDto(c.Name, c.Level, c.MaxLevel, c.IconUrl,
                c.EvolutionLevel, c.MaxEvolutionLevel, c.EvoIconUrl)).ToList(),
            Wins: info.Wins,
            Losses: info.Losses,
            MaxCardLevel: info.MaxCardLevel,
            Analysis: analysis,
            RoyaleApiUrl: $"https://royaleapi.com/player/{Uri.EscapeDataString(playerTag.TrimStart('#'))}",
            Role: info.Role,
            TotalDonations: info.TotalDonations,
            ChallengeMaxWins: info.ChallengeMaxWins,
            LastPathOfLegend: Pol(info.LastPathOfLegend),
            Badges: info.Badges.Select(b => new BadgeDto(b.Name, b.Level, b.MaxLevel, b.Progress, b.Target, b.IconUrl)).ToList(),
            Achievements: info.Achievements.Select(a => new GameAchievementDto(a.Name, a.Stars, a.Value, a.Target, a.Info)).ToList());

        return Ok(profileDto);
    }
}
