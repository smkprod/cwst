using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.Persistence;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>Колесо удачи и награды от главы: пул, лимит в день, значок в составе, пост в чат.</summary>
public class ClanFunTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    private static WarStatus War() => new()
    {
        ClanTag = "#CLAN",
        PeriodType = "warDay",
        Participants =
        [
            new WarParticipant { PlayerTag = "#A", Name = "Анна", DecksUsedToday = 4, DecksUsed = 8 },
            new WarParticipant { PlayerTag = "#B", Name = "Борис", DecksUsedToday = 1, DecksUsed = 5 },
            new WarParticipant { PlayerTag = "#C", Name = "Ушедший", DecksUsedToday = 4, DecksUsed = 4 },
        ],
    };

    private (ClanFunUseCase Uc, List<string> Captions) Build(AppDbContext ctx)
    {
        var captions = new List<string>();
        var api = Stub<IClashRoyaleApi>.Make(s =>
        {
            s.On["GetCurrentWarAsync"] = _ => Task.FromResult<WarStatus?>(War());
            s.On["GetClanMemberRolesAsync"] = _ => Task.FromResult(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                { ["#A"] = "member", ["#B"] = "member" });
        });
        var sender = Stub<INotificationSender>.Make(s =>
            s.On["SendPhotoToChatAsync"] = a => { captions.Add((string)a![2]!); return Task.FromResult(true); });
        var urls = Stub<ICardUrls>.Make(s => s.On["Summary"] = _ => "https://x/card.jpg");
        return (new ClanFunUseCase(api, new PlayerRepository(ctx), new ClanFunRepository(ctx), sender, urls), captions);
    }

    private static async Task<Clan> SeedAsync(AppDbContext ctx)
    {
        var clan = new Clan { ClanTag = "#CLAN", Name = "Клан", TelegramChatId = -100 };
        ctx.Clans.Add(clan);
        await ctx.SaveChangesAsync();
        ctx.Players.Add(new Player { PlayerTag = "#B", Name = "Борис", TelegramUserId = 7, ClanId = clan.Id, AvatarKey = "goblin" });
        await ctx.SaveChangesAsync();
        return clan;
    }

    [Fact]
    public async Task Wheel_PicksOnlyFromPool()
    {
        await using var ctx = _db.New();
        var clan = await SeedAsync(ctx);
        var (uc, captions) = Build(ctx);

        var played = await uc.SpinAsync(clan, "played", "Плюс на неделю", "Глава", 1);
        Assert.Equal(ClanFunUseCase.Outcome.Ok, played.Outcome);
        Assert.Equal("Анна", played.Name);      // ушедший с 4/4 не в составе - не участвует
        Assert.Equal(1, played.PoolSize);

        var linked = await uc.SpinAsync(clan, "linked", null, "Глава", 1);
        Assert.Equal("Борис", linked.Name);
        Assert.Equal("goblin", linked.Avatar);
        Assert.True(linked.Posted);
        Assert.Contains("tg://user?id=7", captions[^1]);
    }

    [Fact]
    public async Task Award_ShowsInRosterAndRespectsLimit()
    {
        await using var ctx = _db.New();
        var clan = await SeedAsync(ctx);
        var (uc, captions) = Build(ctx);

        Assert.Equal(ClanFunUseCase.Outcome.UnknownKind, (await uc.AwardAsync(clan, "#B", "nope", null, "Глава", 1)).Outcome);
        Assert.Equal(ClanFunUseCase.Outcome.NotInClan, (await uc.AwardAsync(clan, "#C", "wall", null, "Глава", 1)).Outcome);

        var r = await uc.AwardAsync(clan, "#B", "wall", "<ни одной пропущенной>", "Глава", 1);
        Assert.Equal(ClanFunUseCase.Outcome.Ok, r.Outcome);
        Assert.Contains("&lt;ни одной пропущенной&gt;", captions[^1]);   // слова главы экранированы

        var events = await new ClanFunRepository(ctx).SinceAsync(clan.Id, DateTime.UtcNow.AddDays(-1));
        Assert.Equal("wall", ClanFunUseCase.ActiveAwards(events, DateTime.UtcNow)["#B"]);
        Assert.Empty(ClanFunUseCase.ActiveAwards(events, DateTime.UtcNow.AddDays(8)));

        for (var i = 1; i < ClanFunUseCase.DailyLimit; i++) await uc.SpinAsync(clan, "all", null, "Глава", 1);
        Assert.Equal(ClanFunUseCase.Outcome.Limit, (await uc.SpinAsync(clan, "all", null, "Глава", 1)).Outcome);
        Assert.Equal(0, (await uc.RecentAsync(clan.Id)).LeftToday);
    }

    [Fact]
    public void ChatFun_DiceByWordAndStablePrediction()
    {
        Assert.Equal("🎯", ChatFunText.Dice("дартс"));
        Assert.Equal("🎰", ChatFunText.Dice("казино"));
        Assert.Contains(ChatFunText.Dice(null), ChatFunText.DiceEmoji);
        var day = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal(ChatFunText.Ru.PredictionFor(42, day), ChatFunText.Ru.PredictionFor(42, day.AddHours(10)));
    }

    [Fact]
    public void ChatPhoto_CountsVisibleText()
    {
        Assert.Equal(5, ChatPhoto.VisibleLength("<a href=\"tg://user?id=1\">Анна</a>&amp;"));
    }
}
