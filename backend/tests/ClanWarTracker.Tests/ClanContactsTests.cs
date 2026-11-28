using ClanWarTracker.Application.UseCases;

namespace ClanWarTracker.Tests;

/// <summary>Контакты кланов из описаний: Telegram и Discord.</summary>
public class ClanContactsTests
{
    [Theory]
    [InlineData("Актив КВ! Наш тг: t.me/ua_legends_cr", "tg", "https://t.me/ua_legends_cr")]
    [InlineData("Чат: https://t.me/+AbCdEf123", "tg", "https://t.me/+AbCdEf123")]
    [InlineData("ТГ - uaclanwar", "tg", "https://t.me/uaclanwar")]
    [InlineData("Telegram: @Cr_Ukraine", "tg", "https://t.me/Cr_Ukraine")]
    [InlineData("пиши @leader_ua", "tg?", "https://t.me/leader_ua")]
    [InlineData("discord.gg/abcDEF", "discord", "https://discord.gg/abcDEF")]
    public void Extract_FindsContact(string desc, string kind, string url)
    {
        var c = Assert.Single(ClanContacts.Extract(desc));
        Assert.Equal((kind, url), (c.Kind, c.Url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Активный клан, КВ обязательно, 4 атаки в день")]
    [InlineData("mail me at clan@gmail.com")]
    public void Extract_NothingWithoutContacts(string? desc) => Assert.Empty(ClanContacts.Extract(desc));
}
