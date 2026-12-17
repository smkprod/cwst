using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using ClanWarTracker.Infrastructure.Persistence;
using ClanWarTracker.Infrastructure.Persistence.Repositories;

namespace ClanWarTracker.Tests;

/// <summary>Твинки: сохранить, переключиться (привязка и клан переезжают), удалить.</summary>
public class PlayerAccountsTests : IDisposable
{
    private readonly TestDb _db = new();
    public void Dispose() => _db.Dispose();

    private static PlayerAccountsUseCase Build(AppDbContext ctx)
    {
        var api = Stub<IClashRoyaleApi>.Make(s =>
        {
            s.On["GetPlayerNameAsync"] = a => Task.FromResult<string?>((string)a![0]! switch { "#MAIN" => "Основа", "#TWINK" => "Твинк", _ => null });
            s.On["GetPlayerClanTagAsync"] = a => Task.FromResult<string?>((string)a![0]! == "#TWINK" ? "#OTHER" : "#HOME");
        });
        var players = new PlayerRepository(ctx);
        var accounts = new PlayerAccountRepository(ctx);
        var entitlements = new EntitlementRepository(ctx);
        var link = new LinkPlayerUseCase(api, new ClanRepository(ctx), players, Stub<INotificationSender>.Make(),
            new AcquisitionRepository(ctx), new PlusAccess(entitlements, players, new ServiceSettingRepository(ctx)), entitlements, accounts);
        return new PlayerAccountsUseCase(accounts, players, new ClanRepository(ctx), api, link);
    }

    [Fact]
    public async Task Switch_MovesLinkAndClan()
    {
        await using var ctx = _db.New();
        var home = new Clan { ClanTag = "#HOME", Name = "Дом" };
        var other = new Clan { ClanTag = "#OTHER", Name = "Твинк-клан" };
        ctx.Clans.AddRange(home, other);
        await ctx.SaveChangesAsync();
        ctx.Players.Add(new Player { PlayerTag = "#MAIN", Name = "Основа", TelegramUserId = 5, ClanId = home.Id });
        await ctx.SaveChangesAsync();
        var uc = Build(ctx);

        Assert.Equal(PlayerAccountsUseCase.Outcome.NotFound, (await uc.AddAsync(5, "#NOPE")).Outcome);
        var (added, list) = await uc.AddAsync(5, "twink");
        Assert.Equal(PlayerAccountsUseCase.Outcome.Ok, added);
        Assert.Equal(["#MAIN", "#TWINK"], list.Select(a => a.Tag));
        Assert.True(list[0].Active);

        var (switched, after) = await uc.SwitchAsync(5, "#TWINK");
        Assert.Equal(PlayerAccountsUseCase.Outcome.Ok, switched);
        Assert.Equal("#TWINK", after[0].Tag);
        Assert.True(after[0].Active);
        await using (var check = _db.New())
        {
            var p = check.Players.Single(x => x.TelegramUserId == 5);
            Assert.Equal("#TWINK", p.PlayerTag);
            Assert.Equal(other.Id, p.ClanId);
        }

        Assert.Equal(PlayerAccountsUseCase.Outcome.Active, (await uc.RemoveAsync(5, "#TWINK")).Outcome);
        Assert.Single((await uc.RemoveAsync(5, "#MAIN")).List);
    }
}
