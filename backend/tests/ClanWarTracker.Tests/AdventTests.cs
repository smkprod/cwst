using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Infrastructure.Persistence;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>Новогодний календарь: только окошко дня, Плюс ровно на вехах серии.</summary>
public class AdventTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    private static AdventUseCase Build(AppDbContext ctx)
    {
        var players = new PlayerRepository(ctx);
        return new AdventUseCase(new AdventRepository(ctx),
            new PlusAccess(new EntitlementRepository(ctx), players, new ServiceSettingRepository(ctx)), players);
    }

    private static DateTime Day(int n) => AdventUseCase.StartUtc.AddDays(n - 1).AddHours(5);

    [Fact]
    public void TodayOf_CountsKyivDays()
    {
        Assert.Equal(0, AdventUseCase.TodayOf(AdventUseCase.StartUtc.AddMinutes(-1)));
        Assert.Equal(1, AdventUseCase.TodayOf(AdventUseCase.StartUtc));
        Assert.Equal(AdventUseCase.Total, AdventUseCase.TodayOf(AdventUseCase.EndUtc.AddMinutes(-1)));
        Assert.Equal(0, AdventUseCase.TodayOf(AdventUseCase.EndUtc));
    }

    [Fact]
    public async Task Open_OnlyToday()
    {
        await using var ctx = _db.New();
        var uc = Build(ctx);
        Assert.Null(await uc.OpenAtAsync(5, 3, Day(2)));   // ещё рано
        Assert.Null(await uc.OpenAtAsync(5, 1, Day(2)));   // уже поздно
        Assert.True((await uc.OpenAtAsync(5, 2, Day(2)))!.IsNew);
        Assert.False((await uc.OpenAtAsync(5, 2, Day(2)))!.IsNew);
    }

    [Fact]
    public async Task Open_GrantsPlusOnMilestonesOnly()
    {
        await using var ctx = _db.New();
        ctx.Players.Add(new Player { PlayerTag = "#P1", Name = "Ёлка", TelegramUserId = 5 });
        await ctx.SaveChangesAsync();
        var uc = Build(ctx);

        var rewards = new List<int>();
        var pro = new List<int>();
        for (var d = 1; d <= AdventUseCase.Total; d++)
        {
            if (d % 10 == 0) continue; // пропуски не мешают серии
            var r = await uc.OpenAtAsync(5, d, Day(d));
            if (r!.RewardDays is { } days) { rewards.Add(days); Assert.NotNull(r.RewardUntil); }
            if (r.ProDays is { } p) { pro.Add(p); Assert.NotNull(r.ProUntil); }
            Assert.False(r.ProNeedsTag);
        }
        Assert.Equal([1, 2, 4], rewards);
        Assert.Equal([3, 7], pro);
        // Clan Pro - продление спонсорства игрока: 10 дней от первой выдачи
        await using var check = _db.New();
        var until = check.Players.Single(x => x.PlayerTag == "#P1").SponsorUntilUtc;
        Assert.NotNull(until);
        Assert.True(until > Day(18).AddDays(9));

        var status = await uc.StatusAtAsync(5, Day(AdventUseCase.Total));
        Assert.Equal(AdventUseCase.Total - AdventUseCase.Total / 10, status.Opened.Count);
        Assert.Equal(AdventUseCase.Total, status.Today);
        Assert.Null(status.NextUtc);
    }
}
