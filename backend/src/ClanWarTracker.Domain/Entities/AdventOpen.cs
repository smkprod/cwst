namespace ClanWarTracker.Domain.Entities;

/// <summary>
/// Открытое окошко новогоднего календаря: 26 окошек с 6 по 31 декабря, каждое можно
/// открыть только в свой день. Привязано к аккаунту Telegram, как и охота на тыквы.
/// </summary>
public class AdventOpen
{
    public int Id { get; set; }
    public long TelegramUserId { get; set; }

    /// <summary>Номер окошка, 1-26.</summary>
    public int Day { get; set; }

    public DateTime OpenedUtc { get; set; }
}
