using System.Globalization;
using System.Net;
using System.Text.Json;
using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Челлендж внутри клана: глава запускает гонку за медали или общую цель, бот
/// объявляет её картинкой в чате, воркер записывает медали, а по сроку (или когда
/// кончилась неделя КВ) бот подводит итог картинкой с победителями.
/// </summary>
public class ClanChallengeUseCase(
    IClashRoyaleApi crApi,
    IClanRepository clans,
    IPlayerRepository players,
    IClanChallengeRepository challenges,
    INotificationSender notifier,
    ICardUrls cardUrls)
{
    public static readonly int[] Durations = [24, 48, 72, 0];   // 0 - до конца недели КВ
    public const int PrizeMax = 80;

    /// <summary>Сколько итог висит в приложении после конца.</summary>
    public static readonly TimeSpan ShowFinished = TimeSpan.FromDays(3);

    public enum Outcome { Ok, AlreadyActive, NoWar, BadInput, NotFound }

    public record Leader(string Tag, string Name, int Gain, string? Avatar);

    public record StatusDto(int Id, string Type, int Goal, string? Prize, string ByName, DateTime StartUtc, DateTime EndUtc,
        string Status, DateTime? FinishedUtc, int Total, int Players, List<Leader> Leaders);

    private record Seen(string N, int F);

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Идущий челлендж клана или недавно завершённый; null - показывать нечего.</summary>
    public async Task<StatusDto?> StatusAsync(int clanId, CancellationToken ct = default)
    {
        var c = await challenges.GetLatestAsync(clanId, ct);
        if (c is null || c.Status == "cancelled") return null;
        if (c.Status == "done" && DateTime.UtcNow - c.FinishedUtc > ShowFinished) return null;
        return await DtoAsync(c, ct);
    }

    public async Task<(Outcome Outcome, StatusDto? Status)> CreateAsync(Clan clan, string type, int hours, int goal,
        string? prize, string byName, long byTg, CancellationToken ct = default)
    {
        if (type is not ("race" or "goal") || !Durations.Contains(hours)) return (Outcome.BadInput, null);
        if (type == "goal" && goal is < 1000 or > 1_000_000) return (Outcome.BadInput, null);
        var latest = await challenges.GetLatestAsync(clan.Id, ct);
        if (latest is { Status: "active" }) return (Outcome.AlreadyActive, null);

        WarStatus? war;
        try { war = await crApi.GetCurrentWarAsync(clan.ClanTag, ct); } catch { war = null; }
        if (war is null) return (Outcome.NoWar, null);

        var now = DateTime.UtcNow;
        var seen = Snapshot(war);
        var c = new ClanChallenge
        {
            ClanId = clan.Id, Type = type, Goal = type == "goal" ? goal : 0, Prize = Clip(prize),
            ByName = byName, ByTelegramUserId = byTg, SeasonId = war.SeasonId, SectionIndex = war.SectionIndex,
            StartUtc = now, EndUtc = now.AddHours(hours > 0 ? hours : 24 * 7),
            BaselineJson = JsonSerializer.Serialize(seen.ToDictionary(kv => kv.Key, kv => kv.Value.F), Json),
            ProgressJson = JsonSerializer.Serialize(seen, Json),
        };
        await challenges.AddAsync(c, ct);
        await AnnounceAsync(clan, c, ct);
        return (Outcome.Ok, await DtoAsync(c, ct));
    }

    /// <summary>Глава отменил идущий челлендж - без итога в чате.</summary>
    public async Task<Outcome> CancelAsync(int clanId, CancellationToken ct = default)
    {
        var c = await challenges.GetLatestAsync(clanId, ct);
        if (c is not { Status: "active" }) return Outcome.NotFound;
        c.Status = "cancelled";
        c.FinishedUtc = DateTime.UtcNow;
        await challenges.SaveChangesAsync(ct);
        return Outcome.Ok;
    }

    /// <summary>Тик воркера: записать свежие медали, закрыть созревшие и прислать итог.</summary>
    public async Task<int> TickAsync(CancellationToken ct = default)
    {
        var finished = 0;
        foreach (var c in await challenges.GetActiveAsync(ct))
        {
            var clan = await clans.GetByIdAsync(c.ClanId, ct);
            if (clan is null) { c.Status = "cancelled"; continue; }
            var now = DateTime.UtcNow;

            WarStatus? war = null;
            try { war = await crApi.GetCurrentWarAsync(clan.ClanTag, ct); } catch { /* попробуем в следующий тик */ }
            var sameWeek = war is not null && war.SeasonId == c.SeasonId && war.SectionIndex == c.SectionIndex;
            if (sameWeek) Record(c, war!);

            // Неделя сменилась - медали обнулились: итог по последним записанным
            var weekOver = war is not null && !sameWeek;
            if (now < c.EndUtc && !weekOver) continue;

            c.Status = "done";
            c.FinishedUtc = now;
            await challenges.SaveChangesAsync(ct);
            await ResultAsync(clan, c, ct);
            finished++;
        }
        await challenges.SaveChangesAsync(ct);
        return finished;
    }

    /// <summary>Медали и имена текущего состава из войны.</summary>
    private static Dictionary<string, Seen> Snapshot(WarStatus war) =>
        war.Participants
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new Seen(g.First().Name, g.First().Fame), StringComparer.OrdinalIgnoreCase);

    private static void Record(ClanChallenge c, WarStatus war)
    {
        var progress = Progress(c);
        foreach (var (tag, s) in Snapshot(war)) progress[tag] = s;
        c.ProgressJson = JsonSerializer.Serialize(progress, Json);
        // Пришёл в клан уже после старта - считаем с медалей, с которыми его впервые увидели
        var baseline = Baseline(c);
        var added = false;
        foreach (var (tag, s) in progress)
            if (!baseline.ContainsKey(tag)) { baseline[tag] = s.F; added = true; }
        if (added) c.BaselineJson = JsonSerializer.Serialize(baseline, Json);
    }

    private static Dictionary<string, int> Baseline(ClanChallenge c) =>
        new(JsonSerializer.Deserialize<Dictionary<string, int>>(c.BaselineJson) ?? [], StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, Seen> Progress(ClanChallenge c) =>
        new(JsonSerializer.Deserialize<Dictionary<string, Seen>>(c.ProgressJson) ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>Прирост медалей каждого с начала челленджа, лучшие первыми.</summary>
    public static List<(string Tag, string Name, int Gain)> Gains(ClanChallenge c)
    {
        var baseline = Baseline(c);
        return Progress(c)
            .Select(kv => (kv.Key, kv.Value.N, Math.Max(0, kv.Value.F - baseline.GetValueOrDefault(kv.Key, kv.Value.F))))
            .OrderByDescending(x => x.Item3).ThenBy(x => x.N)
            .ToList();
    }

    private async Task<StatusDto> DtoAsync(ClanChallenge c, CancellationToken ct)
    {
        var gains = Gains(c);
        var avatars = await AvatarsAsync(c.ClanId, ct);
        return new StatusDto(c.Id, c.Type, c.Goal, c.Prize, c.ByName, c.StartUtc, c.EndUtc, c.Status, c.FinishedUtc,
            gains.Sum(g => g.Gain), gains.Count(g => g.Gain > 0),
            gains.Where(g => g.Gain > 0).Take(10).Select(g => new Leader(g.Tag, g.Name, g.Gain, avatars.GetValueOrDefault(g.Tag))).ToList());
    }

    private async Task<Dictionary<string, string?>> AvatarsAsync(int clanId, CancellationToken ct) =>
        (await players.GetByClanIdAsync(clanId, ct))
            .Where(p => Avatars.Normalize(p.AvatarKey) is not null)
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Avatars.Normalize(g.First().AvatarKey), StringComparer.OrdinalIgnoreCase);

    private async Task AnnounceAsync(Clan clan, ClanChallenge c, CancellationToken ct)
    {
        var t = NotificationSettings.Parse(clan.NotificationSettingsJson).Text;
        var l = ClanChallengeText.For(t);
        var title = Title(c, l);
        var until = Kyiv(c.EndUtc).ToString("d MMMM, HH:mm", CultureInfo.GetCultureInfo(l.Culture));
        var rules = c.Type == "goal" ? string.Format(l.GoalRules, N(c.Goal)) : l.RaceRules;
        var prize = c.Prize is null ? "" : "\n🎁 " + WebUtility.HtmlEncode(string.Format(l.Prize, c.Prize));
        var text = string.Format(l.Announce, WebUtility.HtmlEncode(title), rules, prize, until);
        var card = new SummaryCard(l.Badge, clan.Name, string.Format(l.Until, until), title,
            c.Prize is null ? rules : string.Format(l.Prize, c.Prize), [new("", rules)], [],
            Bg: CardBackgrounds.Seasonal("kingdomFire", DateTime.UtcNow), Kind: "spot");
        await PostAsync(clan, card, text, ct);
    }

    private async Task ResultAsync(Clan clan, ClanChallenge c, CancellationToken ct)
    {
        var t = NotificationSettings.Parse(clan.NotificationSettingsJson).Text;
        var l = ClanChallengeText.For(t);
        var gains = Gains(c).Where(g => g.Gain > 0).ToList();
        var total = gains.Sum(g => g.Gain);
        var avatars = await AvatarsAsync(c.ClanId, ct);
        var linked = (await players.GetByClanIdAsync(c.ClanId, ct))
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string Mention(string tag, string name) =>
            linked.TryGetValue(tag, out var p) ? TelegramMention.Mention(name, p.TelegramUserId, p.TelegramUsername) : WebUtility.HtmlEncode(name);

        var medals = new[] { "🥇", "🥈", "🥉" };
        var top = gains.Take(3).Select((g, i) => $"{medals[i]} {Mention(g.Tag, g.Name)} — +{N(g.Gain)}").ToList();
        var prize = c.Prize is null ? "" : "\n\n🎁 " + WebUtility.HtmlEncode(string.Format(l.Prize, c.Prize));
        var title = Title(c, l);

        string text;
        SummaryCard card;
        var rows = gains.Take(3).Select(g => new SummaryCard.Row(g.Name, "+" + N(g.Gain), avatars.GetValueOrDefault(g.Tag))).ToList();
        if (c.Type == "goal")
        {
            var done = total >= c.Goal;
            text = (done ? l.GoalDone : l.GoalMissed) + string.Format(l.GoalScore, N(total), N(c.Goal))
                + (top.Count > 0 ? "\n\n" + string.Join("\n", top) : "") + prize;
            card = new SummaryCard(l.ResultBadge, clan.Name, title, N(total), string.Format(l.Collected, N(c.Goal)),
                [new(N(c.Goal), l.GoalLabel), new(gains.Count.ToString(), l.Players)],
                rows, Bg: CardBackgrounds.Seasonal(done ? "kingdomSun" : "night", DateTime.UtcNow),
                Avatar: gains.Count > 0 ? avatars.GetValueOrDefault(gains[0].Tag) : null, AvatarLabel: "MVP");
        }
        else
        {
            text = string.Format(l.RaceResult, WebUtility.HtmlEncode(title), top.Count > 0 ? string.Join("\n", top) : l.NoOne, prize);
            card = new SummaryCard(l.ResultBadge, clan.Name, title, gains.Count > 0 ? "+" + N(gains[0].Gain) : "0", l.WinnerGain,
                [new(gains.Count.ToString(), l.Players), new(N(total), l.ClanGain)],
                rows, Bg: CardBackgrounds.Seasonal("kingdomSun", DateTime.UtcNow),
                Avatar: gains.Count > 0 ? avatars.GetValueOrDefault(gains[0].Tag) : null, AvatarLabel: "№1");
        }
        await PostAsync(clan, card, text, ct);
    }

    private static string Title(ClanChallenge c, ClanChallengeText l) =>
        c.Type == "goal" ? string.Format(l.GoalTitle, N(c.Goal)) : l.RaceTitle;

    private async Task PostAsync(Clan clan, SummaryCard card, string text, CancellationToken ct)
    {
        if (clan.TelegramChatId == 0) return;
        try
        {
            await ChatPhoto.PostAsync(notifier, clan.TelegramChatId, clan.TelegramMessageThreadId,
                cardUrls.Summary(card), text, card.Badge,
                () => notifier.SendToChatAsync(clan.TelegramChatId, text, clan.TelegramMessageThreadId, html: true, ct: ct), ct);
        }
        catch { /* чат недоступен - челлендж всё равно идёт, таблица в приложении */ }
    }

    private static DateTime Kyiv(DateTime utc)
    {
        try { return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")); }
        catch { return utc.AddHours(2); }
    }

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ');

    private static string? Clip(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > PrizeMax ? s[..PrizeMax] : s;
    }
}
