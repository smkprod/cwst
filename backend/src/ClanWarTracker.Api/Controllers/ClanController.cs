using ClanWarTracker.Application.DTOs;
using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Application.Security;
using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Enums;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace ClanWarTracker.Api.Controllers;

[ApiController]
[Route("api/clans")]
public class ClanController(
    GetClanStatusUseCase getStatus,
    GetClanDisciplineUseCase getDiscipline,
    GetRaceScoutUseCase getScout,
    GetScoutPlusUseCase getScoutPlus,
    GetClanHqUseCase getHq,
    WarPrepUseCase warPrep,
    ClanAiUseCase clanAi,
    GetClanHistoryUseCase getHistory,
    GetSeasonStatsUseCase getSeason,
    GetSeasonBreakdownUseCase getSeasonBreakdown,
    GetSeasonArchiveUseCase getSeasonArchive,
    NudgePlayersUseCase nudge,
    InviteUnlinkedUseCase invite,
    ClanFunUseCase clanFun,
    ClanChallengeUseCase clanChallenge,
    IPlayerRepository players,
    IClanRepository clans,
    IWarBattleRepository warBattles,
    IClashRoyaleApi crApi,
    ITelegramBotClient bot,
    IMemoryCache cache,
    ServiceAccess access,
    IConfiguration config) : ControllerBase
{
    /// <summary>GET /api/clans/my/status — статус войны клана текущего пользователя.</summary>
    [HttpGet("my/status")]
    public async Task<IActionResult> GetMyClanStatus(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        ClanStatusDto? status;
        try { status = await getStatus.ExecuteAsync(clan!.ClanTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
        if (status is null) return NotFound(new { error = "war_not_found" });

        // Подмешиваем контекст текущего пользователя
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var isAdmin = await IsClanAdminAsync(clan.TelegramChatId, userId, ct);

        // Роль в CR-клане (leader/coLeader → доступ к настройкам бота из Mini App)
        var crRole = await crApi.GetPlayerClanRoleAsync(clan.ClanTag, player!.PlayerTag, ct);
        var isClanLeader = crRole is "leader" or "coLeader";

        // Зашли в чужой клан из панели — фронту нужно и показать об этом плашку,
        // и понимать, какие кнопки рисовать: у владельца все, у модератора ни одной.
        var viewingAsAdmin = Acting is not null;

        return Ok(new { status.ClanTag, status.ClanName, status.PeriodType, status.PeriodIndex,
                        status.DayEndsAtUtc, status.HoursLeft, status.Stats, status.Forecast,
                        status.Race, status.Players, status.Insights, status.WarLog, status.DayLogs,
                        status.ClanBackgroundKey,
                        myPlayerTag = player.PlayerTag,
                        isAdmin = isAdmin || ActingCanManage,
                        isClanLeader = isClanLeader || ActingCanManage,
                        viewingAsAdmin,
                        adminReadOnly = Acting is { } who && !who.Can(ServicePermission.ManageClans),
                        isOwner = IsOwner(userId), reminderHoursBeforeEnd = clan.ReminderHoursBeforeEnd,
                        // Подключён ли бот к чату клана: без чата приложение предлагает его добавить
                        hasChat = clan.TelegramChatId != 0 });
    }

    public record ReminderSettingsRequest(int HoursBeforeEnd);

    /// <summary>
    /// POST /api/clans/my/reminder — за сколько часов до конца военного дня слать
    /// автонапоминания не доигравшим 4/4 (только админ группы). Body: { hoursBeforeEnd: 1..12 }.
    /// </summary>
    [HttpPost("my/reminder")]
    public async Task<IActionResult> SetReminderHours([FromBody] ReminderSettingsRequest req, CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        if (DenyReadOnlyAdmin() is { } readOnly) return readOnly;

        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        if (!ActingCanManage && !await IsClanAdminAsync(clan!.TelegramChatId, userId, ct))
            return StatusCode(403, new { error = "not_admin", message = "Менять время напоминаний может только админ группы" });

        if (req.HoursBeforeEnd is < 1 or > 12)
            return BadRequest(new { error = "bad_hours", message = "Часы до конца дня: от 1 до 12" });

        clan.ReminderHoursBeforeEnd = req.HoursBeforeEnd;
        await clans.SaveChangesAsync(ct);
        return Ok(new { ok = true, reminderHoursBeforeEnd = clan.ReminderHoursBeforeEnd });
    }

    public record NotificationSettingsDto(
        int ReminderHoursBeforeEnd,
        bool RemindersEnabled, string RemindersChannel,
        bool WarStartEnabled, string WarStartChannel,
        bool FinalCallEnabled,
        bool DailyReportEnabled,
        int? WarEndMinuteUtc = null,    // во сколько заканчивается КВ (минуты от 00:00 UTC), null = 10:00 по умолчанию
        bool PerfectDayEnabled = true,  // поздравление «900 за день» в чат
        string Language = "ru",         // язык сообщений бота: ru | uk | en
        // Принимать ли сообщения от других кланов. Выключатель обязан быть заметным:
        // без него единственный способ прекратить нежелательные — жалоба на бота.
        bool AcceptsClanMail = true,
        bool DayRecapEnabled = true,    // вечерние «Итоги дня клана» в чат
        string ReminderTone = "push");  // тон напутствия в напоминаниях: calm | push | hard

    /// <summary>GET /api/clans/my/notification-settings — гибкие настройки уведомлений (админ/лидер).</summary>
    [HttpGet("my/notification-settings")]
    public async Task<IActionResult> GetNotificationSettings(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await CanManageAsync(clan!, player!, ct))
            return StatusCode(403, new { error = "not_admin", message = "Настройки доступны админу группы или лидеру клана" });

        return Ok(ToDto(NotificationSettings.Parse(clan!.NotificationSettingsJson),
                        clan.ReminderHoursBeforeEnd, clan.AcceptsClanMail));
    }

    /// <summary>POST /api/clans/my/notification-settings — сохранить настройки уведомлений.</summary>
    [HttpPost("my/notification-settings")]
    public async Task<IActionResult> SetNotificationSettings([FromBody] NotificationSettingsDto dto, CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (DenyReadOnlyAdmin() is { } readOnly) return readOnly;
        if (!await CanManageAsync(clan!, player!, ct))
            return StatusCode(403, new { error = "not_admin", message = "Настройки доступны админу группы или лидеру клана" });

        if (dto.ReminderHoursBeforeEnd is < 1 or > 12)
            return BadRequest(new { error = "bad_hours", message = "Часы до конца дня: от 1 до 12" });

        if (dto.WarEndMinuteUtc is int end && (end < 0 || end >= 1440))
            return BadRequest(new { error = "bad_time", message = "Время конца дня: 0..1439 минут UTC" });

        clan!.ReminderHoursBeforeEnd = dto.ReminderHoursBeforeEnd;
        clan.AcceptsClanMail = dto.AcceptsClanMail;
        clan.NotificationSettingsJson = new NotificationSettings
        {
            Reminders = new ToggleChannel { Enabled = dto.RemindersEnabled, Channel = NotifyChannelExt.ParseChannel(dto.RemindersChannel) },
            WarStart = new ToggleChannel { Enabled = dto.WarStartEnabled, Channel = NotifyChannelExt.ParseChannel(dto.WarStartChannel) },
            FinalCall = new Toggle { Enabled = dto.FinalCallEnabled },
            DailyReport = new Toggle { Enabled = dto.DailyReportEnabled },
            PerfectDay = new Toggle { Enabled = dto.PerfectDayEnabled },
            DayRecap = new Toggle { Enabled = dto.DayRecapEnabled },
            ReminderTone = NotificationSettings.ParseTone(dto.ReminderTone),
            WarEndMinuteUtc = dto.WarEndMinuteUtc,
            // Нормализуем через разбор: незнакомый код языка станет русским, а не осядет
            // в базе мусором, который потом придётся чистить.
            Language = BotText.ToWire(BotText.ParseLang(dto.Language)),
        }.Serialize();
        await clans.SaveChangesAsync(ct);

        return Ok(ToDto(NotificationSettings.Parse(clan.NotificationSettingsJson),
                        clan.ReminderHoursBeforeEnd, clan.AcceptsClanMail));
    }

    private static NotificationSettingsDto ToDto(NotificationSettings s, int hours, bool acceptsMail) => new(
        hours,
        s.Reminders.Enabled, s.Reminders.Channel.ToWire(),
        s.WarStart.Enabled, s.WarStart.Channel.ToWire(),
        s.FinalCall.Enabled,
        s.DailyReport.Enabled,
        s.WarEndMinuteUtc,
        s.PerfectDay.Enabled,
        BotText.ToWire(s.Lang),
        acceptsMail,
        s.DayRecap.Enabled,
        NotificationSettings.ParseTone(s.ReminderTone));

    /// <summary>Управлять настройками может админ группы или лидер/со-лидер клана.</summary>
    private async Task<bool> CanManageAsync(Clan clan, Player player, CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        // Владелец, зашедший в клан из панели, управляет им наравне с главой:
        // ради этого заход и делался — починить чужие настройки, не прося доступ.
        // Модератор сюда не попадает: у него роль Moderator, и она правом не является.
        if (ActingCanManage) return true;
        if (await IsClanAdminAsync(clan.TelegramChatId, userId, ct)) return true;
        try
        {
            var role = await crApi.GetPlayerClanRoleAsync(clan.ClanTag, player.PlayerTag, ct);
            return role is "leader" or "coLeader";
        }
        catch { return false; }
    }

    /// <summary>GET /api/clans/{tag}/status — статус по тегу (tag без #, напр. ABC123).</summary>
    [HttpGet("{tag}/status")]
    public async Task<IActionResult> GetClanStatus(string tag, CancellationToken ct)
    {
        ClanStatusDto? status2;
        try { status2 = await getStatus.ExecuteAsync("#" + tag.ToUpperInvariant(), ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
        return status2 is null ? NotFound(new { error = "war_not_found" }) : Ok(status2);
    }

    /// <summary>
    /// GET /api/clans/{tag}/overview — витрина любого клана по тегу: подключён ли он к боту,
    /// КВ-трофеи, состав и топ кланов его страны. Нужна игроку, чей клан ещё не с нами:
    /// он видит и своё положение, и куда можно перейти.
    /// </summary>
    [HttpGet("{tag}/overview")]
    public async Task<IActionResult> GetClanOverview(string tag, CancellationToken ct)
    {
        var clanTag = "#" + tag.TrimStart('#').ToUpperInvariant();
        var known = await clans.GetByTagAsync(clanTag, ct);

        CrClanInfo? info;
        ClanWarRanking? rank = null;
        List<CrClanMember> roster;
        try
        {
            info = await crApi.GetClanInfoAsync(clanTag, ct);
            if (info is null && known is null) return NotFound(new { error = "clan_not_found" });

            roster = await crApi.GetClanRosterAsync(clanTag, ct);
            // Рейтинг — приятное дополнение, а не условие показа карточки: он тянет
            // тяжёлые списки топ-1000 и может не ответить.
            try { rank = await crApi.GetClanWarRankingAsync(clanTag, ct); }
            catch { rank = null; }
        }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }

        // Строго по старшинству, внутри ранга — по кубкам: так сразу видно, кто главный
        // и кто тянет клан, а не алфавит.
        var members = roster
            .OrderBy(m => m.Role switch
            {
                "leader" => 0,
                "coLeader" => 1,
                "elder" => 2,
                _ => 3,
            })
            .ThenByDescending(m => m.Trophies)
            .Select(m => new ClanMemberDto(m.Tag, m.Name, m.Role, m.Trophies, m.Donations))
            .ToList();

        return Ok(new ClanOverviewDto(
            ClanTag: clanTag,
            ClanName: info?.Name ?? known?.Name,
            Connected: known is not null,
            WarTrophies: info?.ClanWarTrophies ?? rank?.ClanWarTrophies ?? 0,
            MemberCount: info?.MemberCount ?? (members.Count > 0 ? members.Count : null),
            CountryName: info?.LocationName ?? rank?.CountryName,
            CountryRank: rank?.CountryRank,
            GlobalRank: rank?.GlobalRank,
            CountryTop: rank?.CountryTop.Select(c => new RankedClanDto(
                c.Rank, c.PreviousRank, c.Tag, c.Name, c.WarTrophies, c.Members,
                string.Equals(c.Tag, clanTag, StringComparison.OrdinalIgnoreCase))).ToList() ?? [],
            Description: info?.Description,
            Type: info?.Type,
            ClanScore: info?.ClanScore ?? 0,
            RequiredTrophies: info?.RequiredTrophies ?? 0,
            DonationsPerWeek: info?.DonationsPerWeek ?? 0,
            Members: members));
    }

    /// <summary>
    /// GET /api/clans/{tag}/warlog — журнал прошлых войн любого клана из официального
    /// riverracelog (tag без #). IsOurClan помечает запрошенный клан.
    /// </summary>
    [HttpGet("{tag}/warlog")]
    public async Task<IActionResult> GetClanWarLog(string tag, CancellationToken ct)
    {
        var clanTag = "#" + tag.TrimStart('#').ToUpperInvariant();
        var log = await crApi.GetRiverRaceLogAsync(clanTag, ct);

        var weeks = log.Select(w => new WarLogWeekDto(
            SeasonId: w.SeasonId,
            SectionIndex: w.SectionIndex,
            IsColosseum: w.IsColosseum,
            Standings: w.Standings.Select(s => new WarLogClanDto(
                Rank: s.Rank,
                Tag: s.ClanTag,
                Name: s.ClanName,
                Fame: s.Fame,
                TrophyChange: s.TrophyChange,
                IsOurClan: string.Equals(s.ClanTag, clanTag, StringComparison.OrdinalIgnoreCase),
                Players: s.Participants
                    .OrderByDescending(p => p.Fame)
                    .Select(p => new WarLogPlayerDto(p.PlayerTag, p.Name, p.Fame, p.DecksUsed))
                    .ToList()))
                .ToList()))
            .ToList();

        return Ok(new { clanTag, weeks });
    }

    /// <summary>GET /api/clans/my/history?weeks=8 — история войн по неделям.</summary>
    [HttpGet("my/history")]
    public async Task<IActionResult> GetMyClanHistory([FromQuery] int weeks, CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        var history = await getHistory.ExecuteAsync(
            clan!.Id, weeks is > 0 and <= 26 ? weeks : 8, player!.PlayerTag, ct);
        return Ok(history);
    }

    /// <summary>GET /api/clans/my/season — сезонный зачёт: кто сколько набил за сезон.</summary>
    [HttpGet("my/season")]
    public async Task<IActionResult> GetMyClanSeason(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        var season = await getSeason.ExecuteAsync(clan!.Id, null, ct);
        return season is null
            ? NotFound(new { error = "no_season_data", message = "Данные сезона ещё не накопились" })
            : Ok(season);
    }

    /// <summary>
    /// GET /api/clans/my/season-weeks — разбивка сезона по неделям (Война 1, Война 2 …)
    /// + общий зачёт за сезон. Прошлые недели берутся из официального журнала.
    /// </summary>
    [HttpGet("my/season-weeks")]
    public async Task<IActionResult> GetMyClanSeasonWeeks(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        var data = await getSeasonBreakdown.ExecuteAsync(clan!.ClanTag, ct);
        return data is null
            ? NotFound(new { error = "no_season_data", message = "Данные сезона ещё не накопились" })
            : Ok(data);
    }

    /// <summary>
    /// GET /api/clans/my/season-archive — архив лучших игроков за ПРОШЛЫЕ сезоны
    /// (текущий сезон живёт во вкладке «Сезон»). Пусто, пока не завершится первый сезон.
    /// </summary>
    [HttpGet("my/season-archive")]
    public async Task<IActionResult> GetMyClanSeasonArchive(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        return Ok(await getSeasonArchive.ExecuteAsync(clan!.Id, ct));
    }

    /// <summary>
    /// GET /api/clans/my/war-journal — журнал военных боёв клана за текущую неделю:
    /// кто/когда отыграл КВ и исход, + счёт побед/поражений.
    /// </summary>
    [HttpGet("my/war-journal")]
    public async Task<IActionResult> GetWarJournal(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        // Текущая неделя (сезон+секция) — из текущей гонки.
        WarStatus? war = null;
        try { war = await crApi.GetCurrentWarAsync(clan!.ClanTag, ct); }
        catch { /* API лежит — покажем пусто */ }
        if (war is null) return Ok(new WarJournalDto(0, 0, 0, []));

        var battles = await warBattles.GetByWeekAsync(clan!.Id, war.SeasonId, war.SectionIndex, ct);
        // Отсекаем бои раньше начала военной недели: раньше первый сбор мог затянуть старую
        // историю из боевого лога и пометить её текущей неделей. Только в военные дни — иначе
        // (в тренировочные дни) окно недели ещё не наступило и отфильтровало бы всё.
        if (war.IsWarDay)
            battles = battles.Where(b => b.BattleTimeUtc >= war.WarWeekStartUtc).ToList();
        var won = battles.Count(b => b.Won);

        return Ok(new WarJournalDto(
            Won: won,
            Lost: battles.Count - won,
            Total: battles.Count,
            Battles: battles
                .Select(b => new WarBattleDto(b.PlayerName, b.PlayerTag, b.BattleTimeUtc, b.Won, b.CrownsFor, b.CrownsAgainst))
                .ToList()));
    }

    /// <summary>
    /// GET /api/clans/my/discipline — кто недоигрывает войну, кого приходится пинать
    /// и кто тянет до последнего часа. Заменила «шанс победы»: тем числом глава ничего
    /// сделать не мог, а здесь каждая строка — конкретный человек и конкретный разговор.
    /// </summary>
    [HttpGet("my/discipline")]
    public async Task<IActionResult> GetDiscipline(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        try { return Ok(await getDiscipline.ExecuteAsync(clan!, ct)); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
    }

    /// <summary>
    /// GET /api/clans/my/scout — «Разведка гонки»: досье на каждый клан недели.
    /// </summary>
    [HttpGet("my/scout")]
    public async Task<IActionResult> GetScout(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        RaceScoutDto? scout;
        try { scout = await getScout.ExecuteAsync(clan!.ClanTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }

        return scout is null ? NotFound(new { error = "war_not_found" }) : Ok(scout);
    }

    /// <summary>
    /// GET /api/clans/my/scoutplus — «Разведка+» (Клан Про): лучшие игроки соперников и
    /// распорядок их военного дня. Без спонсора в клане - 403 not_pro, фронт рисует замок.
    /// </summary>
    [HttpGet("my/scoutplus")]
    public async Task<IActionResult> GetScoutPlus(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });

        ScoutPlusDto? scout;
        try { scout = await getScoutPlus.ExecuteAsync(clan!.ClanTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }

        return scout is null ? NotFound(new { error = "war_not_found" }) : Ok(scout);
    }

    /// <summary>GET /api/clans/my/scoutplus/player?tag=… — как играет игрок соперника.</summary>
    [HttpGet("my/scoutplus/player")]
    public async Task<IActionResult> GetScoutPlusPlayer([FromQuery] string tag, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 16) return BadRequest(new { error = "bad_tag" });
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });

        ScoutPlayerPlayDto? play;
        try { play = await getScoutPlus.PlayerAsync(clan!.ClanTag, tag.Trim().ToUpperInvariant(), ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }

        return play is null ? NotFound(new { error = "player_not_in_race" }) : Ok(play);
    }

    /// <summary>
    /// GET /api/clans/my/hq — «Штаб клана» (Клан Про): худшие по войне среди реальных
    /// игроков и дисциплина. Только глава, замы и спонсор: список «кто плохо играет»
    /// в руках рядового игрока превращается в травлю, а не в работу с составом.
    /// </summary>
    [HttpGet("my/hq")]
    public async Task<IActionResult> GetHq(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });

        if (!await CanSeeHqAsync(player!, clan!, ct)) return StatusCode(403, new { error = "not_leader" });

        try { return Ok(await getHq.ExecuteAsync(clan!, ct)); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
    }

    /// <summary>
    /// GET /api/clans/my/scoutplus/brief?tag=…&amp;lang=ru&amp;tz=180 — сводка разведчика от нейросети
    /// по сопернику. 204 - нейросеть не подключена или нечего сказать.
    /// </summary>
    [HttpGet("my/scoutplus/brief")]
    public async Task<IActionResult> GetScoutBrief([FromQuery] string tag, [FromQuery] string? lang, [FromQuery] int tz, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 16) return BadRequest(new { error = "bad_tag" });
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        if (!clanAi.Enabled) return StatusCode(503, new { error = "ai_off" });

        var text = await clanAi.ScoutBriefAsync(clan!, tag.Trim(), PlusController.AiLang(lang), Math.Clamp(tz, -720, 840), ct);
        return text is null ? NoContent() : Ok(text);
    }

    /// <summary>GET /api/clans/my/hq/brief?lang=ru — сводка штаба от нейросети.</summary>
    [HttpGet("my/hq/brief")]
    public async Task<IActionResult> GetHqBrief([FromQuery] string? lang, CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        if (!await CanSeeHqAsync(player!, clan!, ct)) return StatusCode(403, new { error = "not_leader" });
        if (!clanAi.Enabled) return StatusCode(503, new { error = "ai_off" });

        var text = await clanAi.HqBriefAsync(clan!, PlusController.AiLang(lang), ct);
        return text is null ? NoContent() : Ok(text);
    }

    /// <summary>GET /api/clans/my/hq/talk?tag=…&amp;lang=ru — черновик сообщения главы игроку.</summary>
    [HttpGet("my/hq/talk")]
    public async Task<IActionResult> GetHqTalk([FromQuery] string tag, [FromQuery] string? lang, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 16) return BadRequest(new { error = "bad_tag" });
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        if (!await CanSeeHqAsync(player!, clan!, ct)) return StatusCode(403, new { error = "not_leader" });
        if (!clanAi.Enabled) return StatusCode(503, new { error = "ai_off" });

        var text = await clanAi.PlayerTalkAsync(clan!, tag.Trim(), PlusController.AiLang(lang), ct);
        return text is null ? NoContent() : Ok(text);
    }

    /// <summary>
    /// GET /api/clans/my/warprep?fresh=1 — «Военный штаб» (Клан Про): готовность каждого
    /// к КВ. Главе, замам и тому, кто включил Клан Про. 204 - меты ещё нет, собирать не из чего.
    /// </summary>
    [HttpGet("my/warprep")]
    public async Task<IActionResult> GetWarPrep([FromQuery] bool fresh, CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        if (!await CanSeeHqAsync(player!, clan!, ct)) return StatusCode(403, new { error = "not_leader" });
        try
        {
            var s = await warPrep.SummaryAsync(clan!, fresh, ct);
            return s is null ? NoContent() : Ok(s);
        }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
    }

    /// <summary>GET /api/clans/my/warprep/member?tag=… — один игрок с колодами (для главы).</summary>
    [HttpGet("my/warprep/member")]
    public async Task<IActionResult> GetWarPrepMember([FromQuery] string tag, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 16) return BadRequest(new { error = "bad_tag" });
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        if (!await CanSeeHqAsync(player!, clan!, ct)) return StatusCode(403, new { error = "not_leader" });
        var m = await warPrep.MemberAsync(clan!, tag.Trim(), ct);
        return m is null ? NotFound(new { error = "not_in_clan" }) : Ok(m);
    }

    /// <summary>GET /api/clans/my/warprep/me — свои колоды на КВ для любого игрока клана с Клан Про.</summary>
    [HttpGet("my/warprep/me")]
    public async Task<IActionResult> GetMyWarPrep(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        var m = await warPrep.MemberAsync(clan!, player!.PlayerTag, ct);
        return m is null ? NoContent() : Ok(m);
    }

    /// <summary>POST /api/clans/my/warprep/send — разослать соклановцам их колоды в личку (раз в неделю каждому).</summary>
    [HttpPost("my/warprep/send")]
    public async Task<IActionResult> SendWarPrep(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (!await IsClanProAsync(clan!, ct)) return StatusCode(403, new { error = "not_pro" });
        if (!await CanSeeHqAsync(player!, clan!, ct)) return StatusCode(403, new { error = "not_leader" });
        if (Acting is not null) return StatusCode(403, new { error = "read_only" });
        return Ok(await warPrep.SendAsync(clan!, ct));
    }

    /// <summary>Штаб видят глава, замы и спонсор клана; владелец и зашедший из панели - всегда.</summary>
    private async Task<bool> CanSeeHqAsync(Player player, Clan clan, CancellationToken ct)
    {
        if (Acting is not null || IsOwner((long)HttpContext.Items["TelegramUserId"]!)) return true;
        if (player.ClanId == clan.Id && player.IsSponsor(DateTime.UtcNow)) return true;
        try { return await crApi.GetPlayerClanRoleAsync(clan.ClanTag, player.PlayerTag, ct) is "leader" or "coLeader"; }
        catch { return false; }
    }

    /// <summary>
    /// Клан Про: в клане есть действующий спонсор. Владелец и зашедший из панели админ
    /// видят всё - им нужно проверять, как это выглядит у клиентов.
    /// </summary>
    private async Task<bool> IsClanProAsync(Clan clan, CancellationToken ct)
    {
        if (Acting is not null || IsOwner((long)HttpContext.Items["TelegramUserId"]!)) return true;
        var now = DateTime.UtcNow;
        return (await players.GetByClanIdAsync(clan.Id, ct)).Any(p => p.IsSponsor(now));
    }

    /// <summary>
    /// GET /api/clans/my/ranking — место клана в стране и мире по КВ-трофеям
    /// (официальные rankings из CR API; ранги только у топ-1000).
    /// </summary>
    [HttpGet("my/ranking")]
    public async Task<IActionResult> GetClanRanking(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        ClanWarRanking? rank;
        try { rank = await crApi.GetClanWarRankingAsync(clan!.ClanTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
        if (rank is null) return NotFound(new { error = "no_ranking" });

        return Ok(new ClanRankingDto(
            rank.ClanWarTrophies,
            rank.CountryName,
            rank.CountryRank,
            rank.CountryPreviousRank is > 0 ? rank.CountryPreviousRank : null,
            rank.GlobalRank,
            rank.GlobalPreviousRank is > 0 ? rank.GlobalPreviousRank : null,
            rank.CountryTop.Select(c => new RankedClanDto(
                c.Rank, c.PreviousRank, c.Tag, c.Name, c.WarTrophies, c.Members,
                string.Equals(c.Tag, clan!.ClanTag, StringComparison.OrdinalIgnoreCase))).ToList()));
    }

    /// <summary>POST /api/clans/my/nudge — «пнуть» всех не сыгравших (Admin/Leader; Free: до 5 чел.).</summary>
    [HttpPost("my/nudge")]
    public async Task<IActionResult> NudgeSlackers(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        // Пинок уходит сообщениями в чужой чат — модератору его не дают даже тогда,
        // когда он в этом клане и сам лидер: в режиме просмотра не действуют.
        if (DenyReadOnlyAdmin() is { } readOnly) return readOnly;

        var isAdmin = await IsClanAdminAsync(clan!.TelegramChatId, userId, ct);
        var crRole = await crApi.GetPlayerClanRoleAsync(clan.ClanTag, player!.PlayerTag, ct);
        var isClanLeader = crRole is "leader" or "coLeader";

        if (!ActingCanManage && !isAdmin && !isClanLeader)
            return StatusCode(403, new { error = "not_admin", message = "Пинать может только админ группы или лидер клана" });

        NudgePlayersUseCase.NudgeResult? result;
        try { result = await nudge.ExecuteAsync(clan.Id, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CR API"))
            { return StatusCode(503, new { error = "cr_api_token_invalid", message = ex.Message }); }
        return result is null
            ? Conflict(new { error = "no_war_day", message = "Сейчас не день войны — пинать некого" })
            : Ok(result);
    }

    public record WheelRequest(string? Pool, string? Prize);
    public record AwardRequest(string PlayerTag, string Kind, string? Note);

    /// <summary>GET /api/clans/my/fun — последние колёса и награды клана, сколько ещё можно сегодня.</summary>
    [HttpGet("my/fun")]
    public async Task<IActionResult> GetFun(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        return Ok(await clanFun.RecentAsync(clan!.Id, ct));
    }

    /// <summary>POST /api/clans/my/fun/wheel — колесо удачи: случайный победитель из клана, пост в чат.</summary>
    [HttpPost("my/fun/wheel")]
    public async Task<IActionResult> SpinWheel([FromBody] WheelRequest req, CancellationToken ct)
    {
        var (player, clan, deny) = await FunAccessAsync(ct);
        if (deny is not null) return deny;
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var r = await clanFun.SpinAsync(clan!, req.Pool ?? "all", req.Prize, player!.Name, userId, ct);
        return FunResult(r.Outcome, r);
    }

    /// <summary>POST /api/clans/my/fun/award — награда игроку от главы: значок в составе на неделю и пост в чат.</summary>
    [HttpPost("my/fun/award")]
    public async Task<IActionResult> GiveAward([FromBody] AwardRequest req, CancellationToken ct)
    {
        var (player, clan, deny) = await FunAccessAsync(ct);
        if (deny is not null) return deny;
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var tag = LinkPlayerUseCase.Normalize(req.PlayerTag ?? "");
        var r = await clanFun.AwardAsync(clan!, tag, req.Kind ?? "", req.Note, player!.Name, userId, ct);
        return FunResult(r.Outcome, r);
    }

    public record ClanChallengeRequest(string Type, int Hours, int Goal, string? Prize);

    /// <summary>GET /api/clans/my/challenge — идущий или недавно завершённый челлендж клана; null - нет.</summary>
    [HttpGet("my/challenge")]
    public async Task<IActionResult> GetClanChallenge(CancellationToken ct)
    {
        var (_, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        return Ok(await clanChallenge.StatusAsync(clan!.Id, ct));
    }

    /// <summary>POST /api/clans/my/challenge — глава запускает челлендж: анонс картинкой в чат.</summary>
    [HttpPost("my/challenge")]
    public async Task<IActionResult> StartClanChallenge([FromBody] ClanChallengeRequest req, CancellationToken ct)
    {
        var (player, clan, deny) = await FunAccessAsync(ct);
        if (deny is not null) return deny;
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var (outcome, status) = await clanChallenge.CreateAsync(clan!, req.Type ?? "", req.Hours, req.Goal, req.Prize, player!.Name, userId, ct);
        return outcome switch
        {
            ClanChallengeUseCase.Outcome.Ok => Ok(status),
            ClanChallengeUseCase.Outcome.AlreadyActive => Conflict(new { error = "already_active" }),
            ClanChallengeUseCase.Outcome.NoWar => Conflict(new { error = "no_war" }),
            _ => BadRequest(new { error = "bad_input" }),
        };
    }

    /// <summary>POST /api/clans/my/challenge/cancel — глава отменяет идущий челлендж.</summary>
    [HttpPost("my/challenge/cancel")]
    public async Task<IActionResult> CancelClanChallenge(CancellationToken ct)
    {
        var (_, clan, deny) = await FunAccessAsync(ct);
        if (deny is not null) return deny;
        return await clanChallenge.CancelAsync(clan!.Id, ct) == ClanChallengeUseCase.Outcome.Ok
            ? Ok(new { cancelled = true }) : NotFound(new { error = "no_challenge" });
    }

    /// <summary>Колесо и награды - только главе, соруководителю или админу чата; модератору в просмотре - нет.</summary>
    private async Task<(Player? Player, Clan? Clan, IActionResult? Deny)> FunAccessAsync(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return (null, null, error);
        if (DenyReadOnlyAdmin() is { } readOnly) return (null, null, readOnly);
        if (!await CanManageAsync(clan!, player!, ct))
            return (null, null, StatusCode(403, new { error = "not_leader" }));
        return (player, clan, null);
    }

    private IActionResult FunResult(ClanFunUseCase.Outcome outcome, object body) => outcome switch
    {
        ClanFunUseCase.Outcome.Ok => Ok(body),
        ClanFunUseCase.Outcome.Limit => StatusCode(429, new { error = "fun_limit" }),
        ClanFunUseCase.Outcome.EmptyPool => Conflict(new { error = "empty_pool" }),
        ClanFunUseCase.Outcome.NotInClan => NotFound(new { error = "not_in_clan" }),
        _ => BadRequest(new { error = "unknown_kind" }),
    };

    /// <summary>
    /// POST /api/clans/my/invite-unlinked — пост в чат клана: кто из состава ещё не привязал
    /// аккаунт, с кнопкой привязки. Только админ группы или лидер; не чаще раза в сутки.
    /// </summary>
    [HttpPost("my/invite-unlinked")]
    public async Task<IActionResult> InviteUnlinked(CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;
        if (DenyReadOnlyAdmin() is { } readOnly) return readOnly;

        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var isAdmin = await IsClanAdminAsync(clan!.TelegramChatId, userId, ct);
        var crRole = await crApi.GetPlayerClanRoleAsync(clan.ClanTag, player!.PlayerTag, ct);
        if (!ActingCanManage && !isAdmin && crRole is not ("leader" or "coLeader"))
            return StatusCode(403, new { error = "not_admin" });

        InviteUnlinkedUseCase.Result r;
        try { r = await invite.ExecuteAsync(clan.Id, ct); }
        catch (HttpRequestException) { return StatusCode(503, new { error = "cr_api_unavailable" }); }
        return r.Outcome switch
        {
            InviteUnlinkedUseCase.Outcome.Ok => Ok(new { posted = true, unlinked = r.Unlinked }),
            InviteUnlinkedUseCase.Outcome.NoChat => Conflict(new { error = "no_chat" }),
            InviteUnlinkedUseCase.Outcome.TooSoon => StatusCode(429, new { error = "too_soon" }),
            InviteUnlinkedUseCase.Outcome.NobodyToInvite => Conflict(new { error = "nobody" }),
            InviteUnlinkedUseCase.Outcome.SendFailed => StatusCode(502, new { error = "send_failed" }),
            _ => NotFound(new { error = "clan_not_found" }),
        };
    }

    /// <summary>
    /// GET /api/clans/link-candidates?clan=ТЕГ — кто из состава клана ещё не привязан. Для
    /// кнопки «Привязать аккаунт» из чата клана: человек выбирает себя из списка, а не
    /// вспоминает тег. Только кланы, подключённые к боту; данные те же, что в игре публично.
    /// </summary>
    [HttpGet("link-candidates")]
    public async Task<IActionResult> LinkCandidates([FromQuery] string clan, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clan) || clan.Length > 16) return BadRequest(new { error = "bad_tag" });
        var c = await clans.GetByTagAsync("#" + clan.Trim().TrimStart('#').ToUpperInvariant(), ct);
        if (c is null) return NotFound(new { error = "clan_not_found" });
        try
        {
            var list = await invite.UnlinkedAsync(c.Id, c.ClanTag, ct);
            return Ok(new
            {
                clanName = c.Name,
                members = list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(m => new { tag = m.Tag, name = m.Name, role = m.Role, trophies = m.Trophies }),
            });
        }
        catch (HttpRequestException) { return StatusCode(503, new { error = "cr_api_unavailable" }); }
    }

    /// <summary>
    /// GET /api/clans/my/claim-link?tag=#XXXX — ссылка-приглашение для непривязанного игрока.
    ///
    /// Нужна тем, у кого нет @username: их нельзя было привязать командой, а ответить
    /// на их сообщение получалось не всегда — молчуны в чате как раз и есть те, кого
    /// приходится пинать. Лидер берёт ссылку и передаёт её человеку любым способом.
    /// </summary>
    [HttpGet("my/claim-link")]
    public async Task<IActionResult> GetClaimLink([FromQuery] string tag, CancellationToken ct)
    {
        var (player, clan, error) = await ResolvePlayerClanAsync(ct);
        if (error is not null) return error;

        // Ссылка-приглашение даёт права на клан тому, кто по ней перейдёт. Модератору
        // с правом «только смотреть» выдавать её нельзя — это обход его же ограничения.
        if (DenyReadOnlyAdmin() is { } readOnly) return readOnly;

        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var isAdmin = await IsClanAdminAsync(clan!.TelegramChatId, userId, ct);
        var crRole = await crApi.GetPlayerClanRoleAsync(clan.ClanTag, player!.PlayerTag, ct);
        if (!ActingCanManage && !isAdmin && crRole is not ("leader" or "coLeader"))
            return StatusCode(403, new { error = "not_admin", message = "Приглашать может только админ группы или лидер клана" });

        var playerTag = LinkPlayerUseCase.Normalize(tag);

        // Тег обязан быть в текущем составе: иначе лидер по опечатке выдал бы ссылку
        // на постороннего, и тот попал бы в клановую статистику.
        Dictionary<string, string> roles;
        try { roles = await crApi.GetClanMemberRolesAsync(clan.ClanTag, ct); }
        catch (HttpRequestException ex) when ((int)(ex.StatusCode ?? 0) is >= 500 or 429)
            { return StatusCode(503, new { error = "cr_api_unavailable", message = ex.Message }); }
        if (roles.Count > 0 && !roles.ContainsKey(playerTag))
            return NotFound(new { error = "not_in_clan", message = "Этого тега нет в текущем составе клана" });

        var secret = BotSecret();
        if (secret is null)
            return StatusCode(500, new { error = "server_misconfigured", message = "Бот-токен не настроен" });

        var botName = await BotUsernameAsync(ct);
        if (botName is null)
            return StatusCode(503, new { error = "bot_unavailable", message = "Не удалось узнать имя бота" });

        var expires = DateTime.UtcNow + ClaimLink.Lifetime;
        var code = ClaimLink.Create(clan.Id, playerTag, expires, secret);

        return Ok(new
        {
            link = $"https://t.me/{botName}?start={code}",
            playerTag,
            expiresUtc = expires,
        });
    }

    /// <summary>Токен бота — он же ключ подписи приглашений. null — токен не настроен.</summary>
    private string? BotSecret()
    {
        var token = ClanWarTracker.Infrastructure.DependencyInjection.CleanToken(
            Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN")
            ?? config["TELEGRAM_BOT_TOKEN"]
            ?? config["Telegram:BotToken"]);
        return string.IsNullOrEmpty(token) ? null : token;
    }

    /// <summary>@username бота для ссылок. Меняется раз в жизни — держим сутки.</summary>
    private async Task<string?> BotUsernameAsync(CancellationToken ct) =>
        await cache.GetOrCreateAsync("botusername", async e =>
        {
            e.Size = 1;
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24);
            try { return (await bot.GetMe(ct)).Username; }
            catch
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return null;
            }
        });

    private async Task<(Player? Player, Clan? Clan, IActionResult? Error)> ResolvePlayerClanAsync(CancellationToken ct)
    {
        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var player = await players.GetByTelegramIdAsync(userId, ct);
        if (player is null)
            return (null, null, NotFound(new { error = "player_not_linked", message = "Сначала привяжи тег: /link #ТЕГ" }));

        // Админ сервиса смотрит чужой клан. Выходим здесь, до авто-переключения:
        // оно переписывает player.ClanId, и без этого возврата заход в чужой клан
        // молча переносил бы туда самого админа — с его собственной привязкой,
        // напоминаниями и статистикой.
        var (adminClan, adminWho) = await AdminClanOverrideAsync(ct);
        if (adminWho is not null)
        {
            HttpContext.Items["AdminActing"] = adminWho;
            return adminClan is null
                ? (player, null, NotFound(new { error = "clan_not_found" }))
                : (player, adminClan, null);
        }

        var clan = player.ClanId.HasValue ? await clans.GetByIdAsync(player.ClanId.Value, ct) : null;

        // Авто-переключение: если игрок в CR сейчас в другом клане,
        // и этот клан зарегистрирован в сервисе — следуем за игроком.
        try
        {
            var actualTag = await crApi.GetPlayerClanTagAsync(player.PlayerTag, ct);
            if (actualTag is not null && !string.Equals(actualTag, clan?.ClanTag, StringComparison.OrdinalIgnoreCase))
            {
                var actualClan = await clans.GetByTagAsync(actualTag, ct);
                if (actualClan is not null)
                {
                    player.ClanId = actualClan.Id;
                    await players.SaveChangesAsync(ct);
                    clan = actualClan;
                }
            }
        }
        catch
        {
            // CR API недоступен — работаем по сохранённой привязке
        }

        return clan is null
            ? (player, null, NotFound(new { error = "clan_not_found" }))
            : (player, clan, null);
    }

    /// <summary>
    /// Клан, в который админ сервиса зашёл из панели, и с каким правом.
    ///
    /// Заголовком, а не параметром пути: иначе пришлось бы заводить двойник каждой
    /// из полутора десятков ручек «my/…», и любая забытая осталась бы показывать
    /// свой клан вместо выбранного — расхождение, которое заметить почти нельзя.
    /// </summary>
    private async Task<(Clan? Clan, ServiceIdentity? Who)> AdminClanOverrideAsync(CancellationToken ct)
    {
        var raw = Request.Headers["X-Admin-Clan"].ToString();
        if (string.IsNullOrEmpty(raw) || !int.TryParse(raw, out var clanId) || clanId <= 0)
            return (null, null);

        var userId = (long)HttpContext.Items["TelegramUserId"]!;
        var username = HttpContext.Items["TelegramUsername"] as string;
        var me = await access.ResolveAsync(userId, username, ct);
        // Право заходить в кланы выдаётся отдельно: доступ к панели сам по себе
        // ещё не означает, что человеку можно смотреть чужие войны и составы.
        if (!me.Can(ServicePermission.EnterClans)) return (null, null);

        return (await clans.GetByIdAsync(clanId, ct), me);
    }

    /// <summary>
    /// Отказ, если это модератор, зашедший в чужой клан. null — можно.
    ///
    /// Модератору открыт просмотр, но не действия: кнопки в клановых экранах шлют
    /// сообщения в чужой чат и меняют чужие настройки. Отдельный код ошибки нужен,
    /// чтобы фронт написал «только просмотр», а не «ты не админ этого клана».
    /// </summary>
    /// <summary>Кто зашёл в этот клан из панели. null — обычный путь, свой клан.</summary>
    private ServiceIdentity? Acting => HttpContext.Items["AdminActing"] as ServiceIdentity;

    /// <summary>Зашедший из панели вправе здесь распоряжаться наравне с главой.</summary>
    private bool ActingCanManage => Acting?.Can(ServicePermission.ManageClans) == true;

    private IActionResult? DenyReadOnlyAdmin() =>
        Acting is { } who && !who.Can(ServicePermission.ManageClans)
            ? StatusCode(403, new { error = "admin_read_only" })
            : null;

    private bool IsOwner(long userId) => access.IsOwner(userId);

    private async Task<bool> IsClanAdminAsync(long chatId, long userId, CancellationToken ct)
    {
        if (chatId == 0) return false;

        // Кэш 5 минут: /my/status опрашивается каждым открытым Mini App раз в минуту,
        // а GetChatMember — живой сетевой вызов к Telegram (сотни мс на каждый запрос)
        return await cache.GetOrCreateAsync($"tgadmin:{chatId}:{userId}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            try
            {
                var member = await bot.GetChatMember(chatId, userId, ct);
                return member.Status is ChatMemberStatus.Administrator or ChatMemberStatus.Creator;
            }
            catch
            {
                return false; // бот не в чате / чат удалён — не админ
            }
        });
    }
}
