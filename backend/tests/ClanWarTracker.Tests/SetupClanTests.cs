using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>/setup в чате: перепривязка чата старого клана к новому.</summary>
public class SetupClanTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    private static IClashRoyaleApi Api() => Stub<IClashRoyaleApi>.Make(s =>
        s.On["GetClanNameAsync"] = a => Task.FromResult<string?>((string)a![0]! == "#NEW" ? "Новый" : "Старый"));

    [Fact]
    public async Task Setup_ChatOfOldClan_NewClanAlreadyInDb_Rebinds()
    {
        await using (var db = _db.New())
        {
            db.Clans.Add(new Clan { ClanTag = "#OLD", Name = "Старый", TelegramChatId = -100 });
            db.Clans.Add(new Clan { ClanTag = "#NEW", Name = "Новый", TelegramChatId = 0 });
            await db.SaveChangesAsync();
        }
        await using (var db = _db.New())
            Assert.Equal("Новый", await new SetupClanUseCase(Api(), new ClanRepository(db)).ExecuteAsync(-100, "#NEW"));

        await using var check = _db.New();
        Assert.Equal(-100, check.Clans.Single(c => c.ClanTag == "#NEW").TelegramChatId);
        Assert.Equal(0, check.Clans.Single(c => c.ClanTag == "#OLD").TelegramChatId);
    }

    [Fact]
    public async Task Setup_ChatOfOldClan_NewClanUnknown_CreatesNewKeepsOld()
    {
        await using (var db = _db.New())
        {
            db.Clans.Add(new Clan { ClanTag = "#OLD", Name = "Старый", TelegramChatId = -100 });
            await db.SaveChangesAsync();
        }
        await using (var db = _db.New())
            await new SetupClanUseCase(Api(), new ClanRepository(db)).ExecuteAsync(-100, "#NEW");

        await using var check = _db.New();
        Assert.Equal(2, check.Clans.Count());
        Assert.Equal(-100, check.Clans.Single(c => c.ClanTag == "#NEW").TelegramChatId);
    }
}
