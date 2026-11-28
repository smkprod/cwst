using ClanWarTracker.Application.Notifications;

namespace ClanWarTracker.Tests;

/// <summary>Картинка-итог: данные в ссылке подписаны ключом бота.</summary>
public class SummaryCardTests
{
    private static readonly SummaryCard Card = new("Итог дня 2", "Клан", "день 2 из 4", "38 450", "медалей",
        [new("41/48", "сыграли 4/4")], [new("Лена", "900")]);

    [Fact]
    public void Decode_RoundTrip()
    {
        var back = SummaryCard.Decode(SummaryCard.Encode(Card, "key"), "key");
        Assert.NotNull(back);
        Assert.Equal("Лена", back!.Top[0].Name);
        Assert.Equal("41/48", back.Tiles[0].Value);
    }

    [Fact]
    public void Decode_WrongKeyOrTampered_Null()
    {
        var token = SummaryCard.Encode(Card, "key");
        Assert.Null(SummaryCard.Decode(token, "other"));
        Assert.Null(SummaryCard.Decode("x" + token, "key"));
        Assert.Null(SummaryCard.Decode("garbage", "key"));
    }
}
