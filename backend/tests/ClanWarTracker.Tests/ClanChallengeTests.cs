using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.Persistence;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>Челлендж внутри клана: прирост медалей с начала, итог по сроку и со сменой недели.</summary>
public class ClanChallengeTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    private WarStatus _war = War(1, 100, 200);

    private static WarStatus War(int section, int famA, int famB) => new()
    {
        ClanTag = "#CLAN", PeriodType = "warDay", SeasonId = 50, SectionIndex = section,
        Participants =
        [
            new WarParticipant { PlayerTag = "#A", Name = "Анна", Fame = famA },
            new WarParticipant { PlayerTag = "#B", Name = "Борис", Fame = famB },
        ],
    };

    private (ClanChallengeUseCase Uc, List<string> Posts) Build(AppDbContext ctx)
    {
        var posts = new List<string>();
        var api = Stub<IClashRoyaleApi>.Make(s => s.On["GetCurrentWarAsync"] = _ => Task.FromResult<WarStatus?>(_war));
        var sender = Stub<INotificationSender>.Make(s =>
            s.On["SendPhotoToChatAsync"] = a => { posts.Add((string)a![2]!); return Task.FromResult(true); });
        var urls = Stub<ICardUrls>.Make(s => s.On["Summary"] = _ => "https://x/c.jpg");
        return (new ClanChallengeUseCase(api, new ClanRepository(ctx), new PlayerRepository(ctx),
            new ClanChallengeRepository(ctx), sender, urls), posts);
    }

    private static async Task<Clan> SeedAsync(AppDbContext ctx)
    {
        var clan = new Clan { ClanTag = "#CLAN", Name = "Клан", TelegramChatId = -100 };
        ctx.Clans.Add(clan);
        await ctx.SaveChangesAsync();
        ctx.Players.Add(new Player { PlayerTag = "#B", Name = "Борис", TelegramUserId = 7, ClanId = clan.Id, AvatarKey = "hog" });
        await ctx.SaveChangesAsync();
        return clan;
    }

    [Fact]
    public async Task Race_CountsGainSinceStart_AndPostsResult()
    {
        await using var ctx = _db.New();
        var clan = await SeedAsync(ctx);
        var (uc, posts) = Build(ctx);

        var (outcome, _) = await uc.CreateAsync(clan, "race", 24, 0, "Плюс", "Глава", 1);
        Assert.Equal(ClanChallengeUseCase.Outcome.Ok, outcome);
        Assert.Single(posts);                                    // анонс
        Assert.Equal(ClanChallengeUseCase.Outcome.AlreadyActive, (await uc.CreateAsync(clan, "race", 24, 0, null, "Глава", 1)).Outcome);

        _war = War(1, 400, 1100);                                // Анна +300, Борис +900
        Assert.Equal(0, await uc.TickAsync());
        var status = await uc.StatusAsync(clan.Id);
        Assert.Equal(1200, status!.Total);
        Assert.Equal("Борис", status.Leaders[0].Name);
        Assert.Equal("hog", status.Leaders[0].Avatar);

        // Неделя сменилась - итог по последним записанным медалям, не по обнулённым
        _war = War(2, 0, 0);
        Assert.Equal(1, await uc.TickAsync());
        Assert.Equal(2, posts.Count);
        Assert.Contains("tg://user?id=7", posts[^1]);
        Assert.Contains("+900", posts[^1]);
        Assert.Equal("done", (await uc.StatusAsync(clan.Id))!.Status);
    }

    [Fact]
    public async Task Goal_FinishesByDeadline()
    {
        await using var ctx = _db.New();
        var clan = await SeedAsync(ctx);
        var (uc, posts) = Build(ctx);
        Assert.Equal(ClanChallengeUseCase.Outcome.BadInput, (await uc.CreateAsync(clan, "goal", 24, 10, null, "Глава", 1)).Outcome);
        await uc.CreateAsync(clan, "goal", 48, 1000, null, "Глава", 1);

        _war = War(1, 700, 700);                                 // +600 +500 = 1100 ≥ 1000
        var c = await new ClanChallengeRepository(ctx).GetLatestAsync(clan.Id);
        c!.EndUtc = DateTime.UtcNow.AddMinutes(-1);
        await ctx.SaveChangesAsync();

        Assert.Equal(1, await uc.TickAsync());
        Assert.Contains("1 100", posts[^1]);
        Assert.Equal(ClanChallengeUseCase.Outcome.NotFound, await uc.CancelAsync(clan.Id));
    }
}
