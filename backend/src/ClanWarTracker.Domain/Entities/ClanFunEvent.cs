namespace ClanWarTracker.Domain.Entities;

/// <summary>
/// Развлечение клана от главы или соруководителя: колесо удачи выбрало победителя
/// или глава вручил игроку награду. Хранится, чтобы показать награду у имени в
/// составе (неделю) и не дать заспамить чат (лимит в день).
/// </summary>
public class ClanFunEvent
{
    public int Id { get; set; }
    public int ClanId { get; set; }

    /// <summary>"wheel" или "award".</summary>
    public required string Type { get; set; }

    public required string PlayerTag { get; set; }
    public required string PlayerName { get; set; }

    /// <summary>Вид награды (wall, sniper...) или пул колеса (all, played, linked).</summary>
    public required string Kind { get; set; }

    /// <summary>Приз колеса или слова главы к награде.</summary>
    public string? Note { get; set; }

    public required string ByName { get; set; }
    public long ByTelegramUserId { get; set; }
    public DateTime CreatedUtc { get; set; }
}
