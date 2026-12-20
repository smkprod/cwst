using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// «Лестница» рейтинговых боёв (Путь легенд): сколько рейтинга нужно игроку, чтобы
/// попасть в топ-1000, топ-500… топ-1 мира. Пороги - рейтинг игроков на этих местах
/// в мировом рейтинге прямо сейчас (рейтинг кэшируется на 30 минут).
/// </summary>
public class PlayerLadderUseCase(IClashRoyaleApi crApi)
{
    public static readonly int[] StepRanks = [1000, 500, 250, 100, 50, 10, 3, 1];

    /// <summary>Высшая лига Пути легенд: в ней идёт рейтинг и места в мировом топе.</summary>
    public const int TopLeague = 10;

    /// <param name="Need">Сколько рейтинга не хватает до порога; 0 - уже там; null - игрок не в высшей лиге.</param>
    public record Step(int Rank, int Rating, int? Need, bool Reached);

    /// <param name="League">Лига Пути легенд сейчас (1..10); 0 - в рейтинговых не играет.</param>
    /// <param name="Rating">Рейтинг (в высшей лиге) или очки лиги.</param>
    /// <param name="Rank">Место в мире; null - вне топ-1000.</param>
    public record Ladder(int League, int Rating, int? Rank, int BestLeague, int BestRating, int? BestRank,
        int LastLeague, int LastRating, int? LastRank, List<Step> Steps);

    public async Task<Ladder?> ExecuteAsync(string playerTag, CancellationToken ct = default)
    {
        var info = await crApi.GetPlayerInfoAsync(playerTag, ct);
        if (info is null) return null;

        var cur = info.CurrentPathOfLegend;
        var league = cur?.LeagueNumber ?? 0;
        var rating = cur?.Trophies ?? 0;

        List<Domain.Entities.CrRankedPlayer> top = [];
        try { top = (await crApi.GetGlobalRankingAsync(1000, ct)).Players.OrderBy(p => p.Rank).ToList(); }
        catch { /* без топа - лестница без порогов */ }

        int? rank = top.FirstOrDefault(p => string.Equals(p.Tag, info.Tag, StringComparison.OrdinalIgnoreCase))?.Rank;
        if (rank is null && cur is { Rank: > 0 }) rank = cur.Rank;

        var steps = new List<Step>();
        foreach (var r in StepRanks)
        {
            var at = top.FirstOrDefault(p => p.Rank == r) ?? (top.Count >= r ? top[r - 1] : null);
            if (at is null) continue;
            var reached = rank is { } my && my <= r;
            int? need = league >= TopLeague ? (reached ? 0 : Math.Max(1, at.Trophies - rating + 1)) : null;
            steps.Add(new Step(r, at.Trophies, need, reached));
        }

        static int? R(Domain.Entities.CrPathOfLegend? p) => p is { Rank: > 0 } ? p.Rank : null;
        return new Ladder(league, rating, rank,
            info.BestPathOfLegend?.LeagueNumber ?? 0, info.BestPathOfLegend?.Trophies ?? 0, R(info.BestPathOfLegend),
            info.LastPathOfLegend?.LeagueNumber ?? 0, info.LastPathOfLegend?.Trophies ?? 0, R(info.LastPathOfLegend),
            steps);
    }
}
