namespace ClanWarTracker.Domain.Entities;

/// <summary>
/// Сохранённый аккаунт Clash Royale человека: основной и твинки. Активный - тот,
/// к которому сейчас привязан Telegram (Players.PlayerTag); остальные ждут
/// переключения в настройках.
/// </summary>
public class PlayerAccount
{
    public int Id { get; set; }
    public long TelegramUserId { get; set; }
    public required string PlayerTag { get; set; }
    public required string Name { get; set; }
    public DateTime AddedUtc { get; set; }
}
