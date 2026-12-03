using ClanWarTracker.Application.Battles;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// «Clanify Wrapped» - итоги года игрока и его клана сторис, как у Spotify. Всё считается
/// из того, что бот и так копит: недельные снимки КВ (с первого дня в боте), журналы гонок
/// (прошлые кланы) и бои за последний месяц - их храним только месяц, поэтому эти слайды
/// честно подписаны «за месяц».
/// </summary>
public class WrappedUseCase(
    IPlayerRepository players,
    IClanRepository clans,
    IWarSnapshotRepository snapshots,
    IRaceLogRepository raceLog,
    IPlayerBattleRepository battles,
    IClashRoyaleApi crApi,
    GetAchievementsUseCase achievements,
    IPlayerAlertPrefsRepository alertPrefs,
    IMemoryCache cache)
{
    /// <summary>Сколько недель КВ смотреть назад: год с запасом.</summary>
    private const int YearWeeks = 60;

    public record Week(int SeasonId, int SectionIndex, string ClanName, int Fame, int Decks);
    public record Card(int Id, string Name, int Count, string? IconUrl);
    public record Mate(string Name, int Fame);

    /// <param name="Kind">Тип игрока для финального слайда: machine, sniper, owl, grinder, clutch, rookie.</param>
    public record Dto(
        int Year, string Name, string Tag, string? ClanName,
        int Weeks, int Fame, int Decks, double FamePerDeck, Week? BestWeek, int ClansCount,
        int PerfectDays, int MvpWeeks, int WeekStreak,
        int Battles, int Wins, int WinRate, int ThreeCrowns, int BestStreak, Card? TopCard, List<Card> TopCards,
        string? Nemesis, int? NemesisCardId, string? NemesisIcon, int NemesisLosses, int? PeakHour,
        int? FamePercentile, int Players,
        int ClanFame, int ClanWeeks, Week? ClanBestWeek, Mate? ClanMvp, int? ClanRank, int ClanSize, List<Mate> ClanTop,
        string Kind);

    public async Task<Dto?> ExecuteAsync(long telegramUserId, CancellationToken ct = default)
    {
        var me = await players.GetByTelegramIdAsync(telegramUserId, ct);
        if (me is null) return null;
        return await cache.GetOrCreateAsync($"wrapped:{me.PlayerTag}", async e =>
        {
            e.Size = 5;
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30);
            return await BuildAsync(me, telegramUserId, ct);
        });
    }

    private async Task<Dto> BuildAsync(Player me, long tg, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        // В январе итоги - за прошедший год: его и показывают
        var year = now.Month == 1 ? now.Year - 1 : now.Year;
        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);
        var clan = me.ClanId is int cid ? await clans.GetByIdAsync(cid, ct) : null;

        // --- Войны игрока: свои снимки + журналы гонок (там и прошлые кланы) ---
        var weeks = new Dictionary<(int, int), Week>();
        foreach (var r in await snapshots.GetPlayerHistoryAsync(me.PlayerTag, YearWeeks, ct))
        {
            if (r.Snapshot is null || r.Snapshot.CapturedAtUtc < yearStart || r.Snapshot.CapturedAtUtc >= yearEnd || r.Fame <= 0) continue;
            weeks[(r.Snapshot.SeasonId, r.Snapshot.SectionIndex)] =
                new Week(r.Snapshot.SeasonId, r.Snapshot.SectionIndex, r.Snapshot.Clan?.Name ?? clan?.Name ?? "", r.Fame, r.DecksUsed);
        }
        foreach (var r in await raceLog.GetForPlayerAsync(me.PlayerTag, YearWeeks, ct))
        {
            if (r.CreatedUtc < yearStart || r.CreatedUtc >= yearEnd || r.Fame <= 0) continue;
            weeks.TryAdd((r.SeasonId, r.SectionIndex), new Week(r.SeasonId, r.SectionIndex, r.ClanName, r.Fame, r.DecksUsed));
        }
        var fame = weeks.Values.Sum(w => w.Fame);
        var decks = weeks.Values.Sum(w => w.Decks);
        var best = weeks.Values.OrderByDescending(w => w.Fame).FirstOrDefault();

        int perfectDays = 0, mvpWeeks = 0, streak = 0;
        if (clan is not null)
        {
            try
            {
                var a = await achievements.ExecuteAsync(clan.Id, me.PlayerTag, ct);
                int V(string k) => a.Badges.FirstOrDefault(b => b.Key == k)?.Value ?? 0;
                (perfectDays, mvpWeeks, streak) = (V("perfectDays"), V("mvpWeeks"), V("streak"));
            }
            catch { /* без наград - слайд просто короче */ }
        }

        // --- Бои за месяц ---
        var list = await battles.GetSinceAsync(me.PlayerTag, now.AddDays(-31), ct);
        var counted = list.Where(b => b.Result != 0 || b.CrownsFor + b.CrownsAgainst > 0).OrderBy(b => b.BattleTimeUtc).ToList();
        var wins = counted.Count(b => b.Result > 0);
        var three = counted.Count(b => b.Result > 0 && b.CrownsFor >= 3);
        int bestStreak = 0, run = 0;
        foreach (var b in counted)
        {
            run = b.Result > 0 ? run + 1 : 0;
            bestStreak = Math.Max(bestStreak, run);
        }

        var catalog = await GetMetaDecksUseCase.SafeCatalogAsync(crApi, ct);
        var cardCounts = counted
            .SelectMany(b => MetaCard.ParseDeckKey(b.DeckKey).Select(Math.Abs).Distinct())
            .GroupBy(id => id)
            .Select(g => new Card(g.Key, catalog.GetValueOrDefault(g.Key)?.Name ?? "", g.Count(),
                catalog.GetValueOrDefault(g.Key)?.IconUrl is { Length: > 0 } icon ? icon : null))
            .Where(c => c.Name.Length > 0)
            .OrderByDescending(c => c.Count)
            .Take(3)
            .ToList();

        var nemesis = counted.Where(b => b.Result < 0 && !string.IsNullOrEmpty(b.OppArchetype))
            .GroupBy(b => b.OppArchetype!)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();

        var nemesisCard = nemesis is null ? null : Archetypes.KeyCard(nemesis.Key, catalog);

        var tz = (await alertPrefs.GetAsync(tg, ct))?.TzOffsetMinutes ?? TiltMessages.DefaultTzOffsetMinutes;
        int? peakHour = counted.Count >= 10
            ? counted.GroupBy(b => b.BattleTimeUtc.AddMinutes(tz).Hour).OrderByDescending(g => g.Count()).First().Key
            : null;

        // --- Среди всех игроков Clanify: процентиль по медалям КВ за год ---
        var (percentile, total) = await PercentileAsync(fame, yearStart, ct);

        // --- Клан ---
        int clanFame = 0, clanWeeks = 0, clanSize = 0;
        Week? clanBest = null;
        Mate? mvp = null;
        int? rank = null;
        var clanTop = new List<Mate>();
        if (clan is not null)
        {
            var all = await snapshots.GetByClanAsync(clan.Id, YearWeeks, ct);
            var finals = all.Where(s => s.CapturedAtUtc >= yearStart && s.CapturedAtUtc < yearEnd)
                .GroupBy(s => (s.SeasonId, s.SectionIndex))
                .Select(g => g.OrderByDescending(s => s.Source == "log" && s.TotalFame > 0)
                    .ThenByDescending(s => s.TotalFame).ThenByDescending(s => s.PeriodIndex).First())
                .Where(s => s.TotalFame > 0)
                .ToList();
            clanFame = finals.Sum(s => s.TotalFame);
            clanWeeks = finals.Count;
            if (finals.OrderByDescending(s => s.TotalFame).FirstOrDefault() is { } bw)
                clanBest = new Week(bw.SeasonId, bw.SectionIndex, clan.Name, bw.TotalFame, bw.TotalDecksUsed);

            var byPlayer = finals.SelectMany(s => s.Players)
                .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Tag: g.Key, Name: g.OrderByDescending(p => p.Snapshot?.CapturedAtUtc).First().Name, Fame: g.Sum(p => p.Fame)))
                .Where(x => x.Fame > 0)
                .OrderByDescending(x => x.Fame)
                .ToList();
            clanSize = byPlayer.Count;
            clanTop = byPlayer.Take(3).Select(x => new Mate(x.Name, x.Fame)).ToList();
            mvp = clanTop.FirstOrDefault();
            var idx = byPlayer.FindIndex(x => string.Equals(x.Tag, me.PlayerTag, StringComparison.OrdinalIgnoreCase));
            rank = idx >= 0 ? idx + 1 : null;
        }

        var winRate = counted.Count > 0 ? (int)Math.Round(100.0 * wins / counted.Count) : 0;
        var kind = KindOf(weeks.Count, decks, perfectDays, counted.Count, winRate, three, wins, peakHour);

        return new Dto(
            year, me.Name, me.PlayerTag, clan?.Name,
            weeks.Count, fame, decks, decks > 0 ? Math.Round((double)fame / decks, 1) : 0, best,
            weeks.Values.Select(w => w.ClanName).Where(n => n.Length > 0).Distinct().Count(),
            perfectDays, mvpWeeks, streak,
            counted.Count, wins, winRate, three, bestStreak, cardCounts.FirstOrDefault(), cardCounts,
            nemesis is null ? null : Archetypes.Label(nemesis.Key, catalog), nemesisCard,
            nemesisCard is int nc && catalog.GetValueOrDefault(nc)?.IconUrl is { Length: > 0 } ni ? ni : null,
            nemesis?.Count() ?? 0, peakHour,
            percentile, total,
            clanFame, clanWeeks, clanBest, mvp, rank, clanSize, clanTop, kind);
    }

    /// <summary>
    /// В каком проценте лучших игрок по медалям КВ за год - среди всех привязанных к боту.
    /// Считается раз в полчаса на всех: сотни игроков, один запрос.
    /// </summary>
    private async Task<(int? Percentile, int Total)> PercentileAsync(int fame, DateTime yearStart, CancellationToken ct)
    {
        var totals = await cache.GetOrCreateAsync($"wrapped:totals:{yearStart.Year}", async e =>
        {
            e.Size = 20;
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30);
            var tags = (await players.GetAllLinkedAsync(ct)).Select(p => p.PlayerTag).Distinct().ToList();
            var rows = await snapshots.GetPlayersHistoryAsync(tags, YearWeeks, ct);
            return rows.Where(r => r.Snapshot is not null && r.Snapshot.CapturedAtUtc >= yearStart)
                .GroupBy(r => r.PlayerTag, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Sum(r => r.Fame))
                .Where(f => f > 0)
                .ToList();
        }) ?? [];
        if (totals.Count < 10 || fame <= 0) return (null, totals.Count);
        var better = totals.Count(f => f > fame);
        return (Math.Max(1, (int)Math.Ceiling(100.0 * (better + 1) / totals.Count)), totals.Count);
    }

    /// <summary>Тип игрока для финального слайда - по самому яркому, что видно в цифрах.</summary>
    public static string KindOf(int weeks, int decks, int perfectDays, int battles, int winRate, int threeCrowns, int wins, int? peakHour)
    {
        if (weeks >= 8 && decks >= weeks * 15) return "machine";        // почти все колоды каждую неделю
        if (perfectDays >= 5) return "perfect";                          // идеальные дни - норма
        if (wins >= 20 && threeCrowns * 2 >= wins) return "sniper";       // половина побед - три короны
        if (peakHour is >= 0 and < 5) return "owl";                       // играет глубокой ночью
        if (battles >= 150) return "grinder";                             // много боёв за месяц
        if (battles >= 20 && winRate >= 58) return "clutch";              // побеждает чаще большинства
        return weeks + battles > 0 ? "rising" : "rookie";
    }
}
