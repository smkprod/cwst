using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace ClanWarTracker.Tests;

/// <summary>Clanify Wrapped: итоги года из недельных снимков и боёв.</summary>
public class WrappedTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData(10, 160, 0, 0, 0, 0, 0, null, "machine")]
    [InlineData(3, 20, 6, 0, 0, 0, 0, null, "perfect")]
    [InlineData(0, 0, 0, 40, 60, 12, 24, null, "sniper")]
    [InlineData(0, 0, 0, 30, 50, 0, 15, 2, "owl")]
    [InlineData(0, 0, 0, 0, 0, 0, 0, null, "rookie")]
    public void KindOf_PicksBrightestTrait(int weeks, int decks, int perfect, int battles, int wr, int three, int wins, int? hour, string kind) =>
        Assert.Equal(kind, WrappedUseCase.KindOf(weeks, decks, perfect, battles, wr, three, wins, hour));

    [Fact]
    public async Task Execute_SumsYearOfWarAndClan()
    {
        var y = DateTime.UtcNow.Year;
        await using (var db = _db.New())
        {
            var clan = new Clan { ClanTag = "#C", Name = "Клан" };
            db.Clans.Add(clan);
            await db.SaveChangesAsync();
            db.Players.Add(new Player { PlayerTag = "#ME", Name = "Я", TelegramUserId = 7, ClanId = clan.Id });
            foreach (var (section, mine, mate) in new[] { (0, 2000, 3000), (1, 2800, 1000) })
                db.WarSnapshots.Add(new WarSnapshot
                {
                    ClanId = clan.Id, SeasonId = 140, SectionIndex = section, PeriodIndex = 6, PeriodType = "warDay",
                    Source = "log", TotalFame = mine + mate, TotalDecksUsed = 32, CapturedAtUtc = new DateTime(y, 1, 10 + section * 7, 0, 0, 0, DateTimeKind.Utc),
                    Players = [new PlayerWarSnapshot { PlayerTag = "#ME", Name = "Я", Fame = mine, DecksUsed = 16 },
                               new PlayerWarSnapshot { PlayerTag = "#M2", Name = "Друг", Fame = mate, DecksUsed = 16 }],
                });
            await db.SaveChangesAsync();
        }

        await using var ctx = _db.New();
        var snaps = new WarSnapshotRepository(ctx);
        var uc = new WrappedUseCase(new PlayerRepository(ctx), new ClanRepository(ctx), snaps, new RaceLogRepository(ctx),
            new PlayerBattleRepository(ctx), Stub<IClashRoyaleApi>.Make(), new GetAchievementsUseCase(snaps),
            new PlayerAlertPrefsRepository(ctx), new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));
        var w = await uc.ExecuteAsync(7);

        Assert.NotNull(w);
        Assert.Equal((2, 4800, 32), (w!.Weeks, w.Fame, w.Decks));
        Assert.Equal(2800, w.BestWeek!.Fame);
        Assert.Equal((8800, 2, 1), (w.ClanFame, w.ClanWeeks, w.ClanRank));
        Assert.Equal("Я", w.ClanMvp!.Name);
        Assert.Null(await uc.ExecuteAsync(999));
    }
}
