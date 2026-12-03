using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>Разные люди за период - не сумма дневных посещений.</summary>
public class ActivityUniqueTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task CountUnique_SamePersonManyDays_CountedOnce()
    {
        await using var db = _db.New();
        var a = new Player { PlayerTag = "#A", Name = "A", TelegramUserId = 1 };
        var b = new Player { PlayerTag = "#B", Name = "B", TelegramUserId = 2 };
        db.Players.AddRange(a, b);
        await db.SaveChangesAsync();
        var repo = new ActivityRepository(db);
        foreach (var d in new[] { "2026-11-10", "2026-11-11", "2026-11-12" }) await repo.TouchAsync(a.Id, d, false);
        await repo.TouchAsync(a.Id, "2026-11-13", true);
        await repo.TouchAsync(b.Id, "2026-11-12", false);

        var daily = await repo.GetDailyAsync("2026-11-01");
        Assert.Equal(5, daily.Values.Sum(v => v.Active));                    // посещений по дням
        Assert.Equal((2, 1), await repo.CountUniqueAsync("2026-11-01"));     // а людей - двое
    }
}
