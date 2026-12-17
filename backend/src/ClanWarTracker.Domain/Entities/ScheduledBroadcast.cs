namespace ClanWarTracker.Domain.Entities;

/// <summary>Рассылка владельца, отложенная на время: воркер отправит её сам.</summary>
public class ScheduledBroadcast
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
    public bool ToDm { get; set; }
    public bool ToChats { get; set; }

    /// <summary>file_id картинок, уже загруженных в Telegram при создании; null - без картинок.</summary>
    public string? PhotoIdsJson { get; set; }

    public DateTime SendAtUtc { get; set; }
    public long CreatedByTelegramUserId { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>"pending", "sending", "sent", "cancelled".</summary>
    public string Status { get; set; } = "pending";

    public int SentDm { get; set; }
    public int SentChats { get; set; }
    public int FailedDm { get; set; }
    public int FailedChats { get; set; }
    public DateTime? SentUtc { get; set; }
}
