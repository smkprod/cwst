using System.Net;
using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Развлечения клана для главы и соруководителей: колесо удачи (случайный победитель
/// из состава - под розыгрыш, приз решает глава) и награды игрокам (титул у имени в
/// составе на неделю). Оба - пост картинкой в чат клана с упоминанием героя.
/// </summary>
public class ClanFunUseCase(
    IClashRoyaleApi crApi,
    IPlayerRepository players,
    IClanFunRepository fun,
    INotificationSender notifier,
    ICardUrls cardUrls)
{
    public static readonly string[] AwardKinds = ["wall", "sniper", "soul", "machine", "rocket", "donor", "comeback", "legend"];
    public static readonly string[] Pools = ["all", "played", "linked"];

    /// <summary>Сколько постов в день на клан: развлечение, а не спам в чат.</summary>
    public const int DailyLimit = 10;

    /// <summary>Сколько держится награда у имени в составе.</summary>
    public static readonly TimeSpan AwardShown = TimeSpan.FromDays(7);

    public const int NoteMax = 80;

    public enum Outcome { Ok, EmptyPool, Limit, UnknownKind, NotInClan }

    /// <param name="Names">Имена из пула для анимации колеса (до 40).</param>
    public record WheelResult(Outcome Outcome, string? Name = null, string? Tag = null, string? Avatar = null,
        int PoolSize = 0, List<string>? Names = null, bool Posted = false);

    public record AwardResult(Outcome Outcome, bool Posted = false);

    public record FunEventDto(string Type, string PlayerTag, string PlayerName, string Kind, string? Note, string ByName, DateTime CreatedUtc);

    /// <summary>Последние события клана за неделю и сколько ещё можно сегодня.</summary>
    public record Recent(List<FunEventDto> Events, int LeftToday);

    public async Task<Recent> RecentAsync(int clanId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var week = await fun.SinceAsync(clanId, now - AwardShown, ct);
        var today = week.Count(e => e.CreatedUtc >= now.Date);
        return new Recent(week.Take(20).Select(Dto).ToList(), Math.Max(0, DailyLimit - today));
    }

    /// <summary>Действующие награды по тегу (последняя за неделю) - для значка в составе.</summary>
    public static Dictionary<string, string> ActiveAwards(IEnumerable<ClanFunEvent> events, DateTime nowUtc) =>
        events.Where(e => e.Type == "award" && nowUtc - e.CreatedUtc < AwardShown)
            .OrderByDescending(e => e.CreatedUtc)
            .GroupBy(e => e.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Kind, StringComparer.OrdinalIgnoreCase);

    public async Task<WheelResult> SpinAsync(Clan clan, string pool, string? prize, string byName, long byTg,
        CancellationToken ct = default, Random? rng = null)
    {
        if (!Pools.Contains(pool)) pool = "all";
        if (await LeftTodayAsync(clan.Id, ct) <= 0) return new(Outcome.Limit);

        var candidates = await PoolAsync(clan, pool, ct);
        if (candidates.Count == 0) return new(Outcome.EmptyPool);

        var winner = candidates[(rng ?? Random.Shared).Next(candidates.Count)];
        var linked = await players.GetByTagAsync(winner.Tag, ct);
        var avatar = Avatars.Normalize(linked?.AvatarKey);
        prize = Clip(prize);

        await fun.AddAsync(new ClanFunEvent
        {
            ClanId = clan.Id, Type = "wheel", PlayerTag = winner.Tag, PlayerName = winner.Name, Kind = pool,
            Note = prize, ByName = byName, ByTelegramUserId = byTg, CreatedUtc = DateTime.UtcNow,
        }, ct);

        var t = NotificationSettings.Parse(clan.NotificationSettingsJson).Text;
        var l = ChatCardText.For(t);
        var ft = FunText.For(t);
        var card = new SummaryCard(l.WheelBadge, clan.Name, string.Format(l.WheelPool, candidates.Count),
            winner.Name, prize is null ? ft.WheelNoPrize : string.Format(l.WheelPrize, prize),
            [], [], Bg: CardBackgrounds.Seasonal(CardBackgrounds.Wheel, DateTime.UtcNow),
            Avatar: avatar, AvatarLabel: l.Winner, Kind: "spot");
        var mention = TelegramMention.Mention(winner.Name, linked?.TelegramUserId, linked?.TelegramUsername);
        var text = string.Format(ft.WheelCaption, mention,
            prize is null ? ft.WheelNoPrize : WebUtility.HtmlEncode(string.Format(l.WheelPrize, prize)));
        var posted = await PostAsync(clan, card, text, ct);

        var names = candidates.Select(c => c.Name).OrderBy(_ => Random.Shared.Next()).Take(40).ToList();
        return new(Outcome.Ok, winner.Name, winner.Tag, avatar, candidates.Count, names, posted);
    }

    public async Task<AwardResult> AwardAsync(Clan clan, string playerTag, string kind, string? note,
        string byName, long byTg, CancellationToken ct = default)
    {
        if (!AwardKinds.Contains(kind)) return new(Outcome.UnknownKind);
        if (await LeftTodayAsync(clan.Id, ct) <= 0) return new(Outcome.Limit);

        var member = (await PoolAsync(clan, "all", ct))
            .FirstOrDefault(c => string.Equals(c.Tag, playerTag, StringComparison.OrdinalIgnoreCase));
        if (member is null) return new(Outcome.NotInClan);
        var linked = await players.GetByTagAsync(member.Tag, ct);
        note = Clip(note);

        await fun.AddAsync(new ClanFunEvent
        {
            ClanId = clan.Id, Type = "award", PlayerTag = member.Tag, PlayerName = member.Name, Kind = kind,
            Note = note, ByName = byName, ByTelegramUserId = byTg, CreatedUtc = DateTime.UtcNow,
        }, ct);

        var t = NotificationSettings.Parse(clan.NotificationSettingsJson).Text;
        var l = ChatCardText.For(t);
        var ft = FunText.For(t);
        var title = ft.Award(kind);
        // На картинке - без эмодзи: шрифт карточки их не рисует
        var plainTitle = title.Contains(' ') ? title[(title.IndexOf(' ') + 1)..] : title;
        var card = new SummaryCard(l.AwardBadge, clan.Name, string.Format(l.AwardBy, byName),
            member.Name, note is null ? plainTitle : $"{plainTitle} — {note}",
            [], [], Bg: CardBackgrounds.Seasonal(CardBackgrounds.Award, DateTime.UtcNow),
            Avatar: Avatars.Normalize(linked?.AvatarKey), AvatarLabel: plainTitle.Split(' ')[0], Kind: "spot");
        var mention = TelegramMention.Mention(member.Name, linked?.TelegramUserId, linked?.TelegramUsername);
        var text = string.Format(ft.AwardCaption, WebUtility.HtmlEncode(title), mention, WebUtility.HtmlEncode(byName))
            + (note is null ? "" : string.Format(ft.AwardNote, WebUtility.HtmlEncode(note)));
        return new(Outcome.Ok, await PostAsync(clan, card, text, ct));
    }

    private async Task<int> LeftTodayAsync(int clanId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return DailyLimit - (await fun.SinceAsync(clanId, now.Date, ct)).Count;
    }

    private record Candidate(string Tag, string Name);

    /// <summary>
    /// Кто участвует: текущий состав из войны (там есть имена), «сыграли» - 4/4 сегодня в
    /// день войны или хоть одна колода за неделю на тренировке, «в боте» - привязанные.
    /// </summary>
    private async Task<List<Candidate>> PoolAsync(Clan clan, string pool, CancellationToken ct)
    {
        WarStatus? war = null;
        try { war = await crApi.GetCurrentWarAsync(clan.ClanTag, ct); } catch { /* ниже - из базы */ }
        Dictionary<string, string> roles;
        try { roles = await crApi.GetClanMemberRolesAsync(clan.ClanTag, ct); }
        catch { roles = new(StringComparer.OrdinalIgnoreCase); }

        var clanPlayers = await players.GetByClanIdAsync(clan.Id, ct);
        var linkedTags = clanPlayers.Where(p => p.TelegramUserId is not null || !string.IsNullOrEmpty(p.TelegramUsername))
            .Select(p => p.PlayerTag).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (war is null)
            return clanPlayers
                .Where(p => (roles.Count == 0 || roles.ContainsKey(p.PlayerTag)) && (pool != "linked" || linkedTags.Contains(p.PlayerTag)))
                .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Candidate(g.Key, g.First().Name)).ToList();

        var roster = WarRoster.CurrentMemberTags(war, roles);
        return war.Participants
            .Where(p => roster.Contains(p.PlayerTag))
            .Where(p => pool switch
            {
                "played" => war.IsWarDay ? p.DecksUsedToday >= 4 : p.DecksUsed > 0,
                "linked" => linkedTags.Contains(p.PlayerTag),
                _ => true,
            })
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Candidate(g.Key, g.First().Name)).ToList();
    }

    private async Task<bool> PostAsync(Clan clan, SummaryCard card, string text, CancellationToken ct)
    {
        if (clan.TelegramChatId == 0) return false;
        try
        {
            await ChatPhoto.PostAsync(notifier, clan.TelegramChatId, clan.TelegramMessageThreadId,
                cardUrls.Summary(card), text, card.Badge,
                () => notifier.SendToChatAsync(clan.TelegramChatId, text, clan.TelegramMessageThreadId, html: true, ct: ct), ct);
            return true;
        }
        catch { return false; }
    }

    private static string? Clip(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > NoteMax ? s[..NoteMax] : s;
    }

    private static FunEventDto Dto(ClanFunEvent e) =>
        new(e.Type, e.PlayerTag, e.PlayerName, e.Kind, e.Note, e.ByName, e.CreatedUtc);
}
