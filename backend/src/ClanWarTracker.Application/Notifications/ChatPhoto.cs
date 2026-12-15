using System.Net;
using System.Text.RegularExpressions;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.Notifications;

/// <summary>
/// Сообщение в чат клана картинкой: картинка, а текст с упоминаниями - подписью под
/// ней, одним сообщением. Подпись в Telegram - до 1024 видимых символов; длиннее -
/// картинка с короткой подписью и текст отдельным сообщением. Не дошла картинка -
/// текст уходит всё равно: отчёт без картинки лучше, чем никакого.
/// </summary>
public static partial class ChatPhoto
{
    public const int CaptionMax = 1024;

    /// <summary>Сколько символов увидит Telegram: без HTML-тегов и с раскрытыми &amp;amp;.</summary>
    public static int VisibleLength(string html) => WebUtility.HtmlDecode(TagRegex().Replace(html, "")).Length;

    /// <param name="sendText">Как отправить текст без картинки (обычное сообщение, с кнопкой и т.п.).
    /// Бросает при сбое - как и SendToChatAsync, вызывающий решает, повторять ли.</param>
    public static async Task PostAsync(INotificationSender notifier, long chatId, int? threadId,
        string? photoUrl, string html, string shortCaption, Func<Task> sendText, CancellationToken ct)
    {
        if (photoUrl is not null)
        {
            if (VisibleLength(html) <= CaptionMax)
            {
                if (await notifier.SendPhotoToChatAsync(chatId, photoUrl, html, threadId, html: true, ct: ct)) return;
            }
            else
            {
                await notifier.SendPhotoToChatAsync(chatId, photoUrl, shortCaption, threadId, ct: ct);
            }
        }
        await sendText();
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();
}
