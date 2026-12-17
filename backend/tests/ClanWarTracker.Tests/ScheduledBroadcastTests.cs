using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.Persistence;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>Отложенная рассылка: уходит только в своё время и один раз; отменённая не уходит.</summary>
public class ScheduledBroadcastTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task SendsOnceWhenDue_AndCancelledNever()
    {
        await using var ctx = _db.New();
        ctx.Players.Add(new Player { PlayerTag = "#A", Name = "А", TelegramUserId = 11 });
        await ctx.SaveChangesAsync();
        var dms = new List<string>();
        var sender = Stub<INotificationSender>.Make(s =>
            s.On["TrySendToUserAsync"] = a => { dms.Add((string)a![1]!); return Task.FromResult(true); });
        var players = new PlayerRepository(ctx);
        var repo = new ScheduledBroadcastRepository(ctx);
        var uc = new ScheduledBroadcastUseCase(repo, new OwnerBroadcastUseCase(new ClanRepository(ctx), players, sender), sender);

        Assert.Null(await uc.ScheduleAsync("прошлое", true, false, null, DateTime.UtcNow.AddMinutes(-1), 1));
        var a = await uc.ScheduleAsync("привет", true, false, null, DateTime.UtcNow.AddHours(1), 1);
        var b = await uc.ScheduleAsync("отменю", true, false, null, DateTime.UtcNow.AddHours(1), 1);
        Assert.True(await uc.CancelAsync(b!.Id));

        Assert.Equal(0, await uc.TickAsync());
        foreach (var row in ctx.ScheduledBroadcasts) row.SendAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await ctx.SaveChangesAsync();

        Assert.Equal(1, await uc.TickAsync());
        Assert.Equal(0, await uc.TickAsync());
        Assert.Contains("привет", dms);
        Assert.DoesNotContain("отменю", dms);
        var list = await uc.ListAsync();
        Assert.Equal("sent", list.Single(x => x.Id == a!.Id).Status);
        Assert.Equal(1, list.Single(x => x.Id == a!.Id).SentDm);
    }
}
