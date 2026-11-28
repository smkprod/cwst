using System.Net;
using System.Text;
using ClanWarTracker.Application.UseCases;
using ClanWarTracker.Infrastructure.News;
using Microsoft.Extensions.Configuration;

namespace ClanWarTracker.Tests;

/// <summary>Новости из публичных Telegram-каналов: веб-версия t.me/s/имя.</summary>
public class TelegramFeedTests
{
    [Theory]
    [InlineData("@cr_news_ua", "https://t.me/s/cr_news_ua")]
    [InlineData("t.me/cr_news_ua", "https://t.me/s/cr_news_ua")]
    [InlineData("https://t.me/s/cr_news_ua/", "https://t.me/s/cr_news_ua")]
    [InlineData("https://supercell.com/en/games/clashroyale/blog/", "https://supercell.com/en/games/clashroyale/blog/")]
    public void NormalizeFeed_TelegramForms(string input, string expected) =>
        Assert.Equal(expected, ChannelUseCase.NormalizeFeed(input));

    private const string Html = """
        <div class="tgme_channel_info"></div>
        <div class="tgme_widget_message text_not_supported_wrap js-widget_message" data-post="cr_news_ua/101" data-view="x">
          <a class="tgme_widget_message_photo_wrap blured" style="width:800px;background-image:url('https://cdn4.telesco.pe/file/abc.jpg')"></a>
          <div class="tgme_widget_message_text js-message_text" dir="auto"><b>Баланс 2 декабря</b><br/>Хог Райдер ослаблен на 4%, Мега рыцарь усилен. Изменения вступят в силу в среду.</div>
          <time datetime="2026-11-28T10:00:00+00:00" class="time">10:00</time>
        </div>
        <div class="tgme_widget_message js-widget_message" data-post="cr_news_ua/102">
          <div class="tgme_widget_message_text js-message_text" dir="auto">#реклама Лучшее казино, промокод внутри, заходи и выигрывай прямо сейчас!!!</div>
          <time datetime="2026-11-28T11:00:00+00:00" class="time">11:00</time>
        </div>
        """;

    private sealed class Fake : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Html, Encoding.UTF8, "text/html") });
    }

    [Fact]
    public async Task ReadAsync_ParsesPostsAndSkipsAds()
    {
        var reader = new FeedReader(new HttpClient(new Fake()), new ConfigurationBuilder().Build());
        var item = Assert.Single(await reader.ReadAsync("https://t.me/s/cr_news_ua"));
        Assert.Equal("tg:cr_news_ua/101", item.Key);
        Assert.Equal("Баланс 2 декабря", item.Title);
        Assert.Contains("Хог Райдер ослаблен", item.Summary);
        Assert.Equal("https://t.me/cr_news_ua/101", item.Link);
        Assert.Equal("https://cdn4.telesco.pe/file/abc.jpg", item.ImageUrl);
        Assert.Equal(new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc), item.PublishedUtc);
    }
}
