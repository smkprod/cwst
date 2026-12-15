namespace ClanWarTracker.Domain.Entities;

/// <summary>
/// Челлендж внутри клана от главы: гонка «кто больше медалей» или общая цель клана.
/// Считается по медалям КВ текущей недели: на старте запоминаем медали каждого,
/// дальше воркер записывает свежие - разница и есть результат. Неделя КВ кончилась
/// раньше срока - итог по последним записанным медалям.
/// </summary>
public class ClanChallenge
{
    public int Id { get; set; }
    public int ClanId { get; set; }

    /// <summary>"race" - кто больше медалей; "goal" - клан вместе набирает цель.</summary>
    public required string Type { get; set; }

    /// <summary>Цель клана в медалях (для "goal").</summary>
    public int Goal { get; set; }

    public string? Prize { get; set; }
    public required string ByName { get; set; }
    public long ByTelegramUserId { get; set; }

    /// <summary>Неделя КВ, в которой идёт челлендж: медали недели сбрасываются в понедельник.</summary>
    public int SeasonId { get; set; }
    public int SectionIndex { get; set; }

    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }

    /// <summary>Медали на старте: {"#TAG": 1200}.</summary>
    public string BaselineJson { get; set; } = "{}";

    /// <summary>Последние известные медали и имена: {"#TAG": {"n": "Имя", "f": 2400}}.</summary>
    public string ProgressJson { get; set; } = "{}";

    /// <summary>"active", "done" или "cancelled".</summary>
    public string Status { get; set; } = "active";

    public DateTime? FinishedUtc { get; set; }
}
