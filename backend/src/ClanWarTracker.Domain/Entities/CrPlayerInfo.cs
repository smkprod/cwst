namespace ClanWarTracker.Domain.Entities;

public class CrPlayerInfo
{
    public required string Tag { get; set; }
    public required string Name { get; set; }
    public int ExpLevel { get; set; }
    public int Trophies { get; set; }
    public int BestTrophies { get; set; }
    public int ClanWarTrophies { get; set; }
    public string? ClanTag { get; set; }
    public string? ClanName { get; set; }
    public string? ArenaName { get; set; }

    // --- Дополнительные поля из /players/{tag} (только реальные данные API) ---
    public int WarDayWins { get; set; }              // победы в военных днях за карьеру
    public int BattleCount { get; set; }             // всего боёв
    public int Wins { get; set; }                    // побед за карьеру
    public int Losses { get; set; }                  // поражений за карьеру

    /// <summary>
    /// Максимальный игровой уровень карты на данный момент (у обычных карт).
    /// Нужен, чтобы переводить уровни из API в игровые — см. CrCard.Level.
    /// </summary>
    public int MaxCardLevel { get; set; }
    public int ThreeCrownWins { get; set; }          // победы «3 короны»
    public int CurrentWinLoseStreak { get; set; }    // текущая серия (отриц. = поражения)
    public CrPathOfLegend? CurrentPathOfLegend { get; set; }
    public CrPathOfLegend? BestPathOfLegend { get; set; }
    public string? CurrentFavouriteCard { get; set; }
    public List<CrDeckCard> CurrentDeck { get; set; } = [];

    public List<CrCard> Cards { get; set; } = [];

    // --- Для профиля игрока ---
    /// <summary>Роль в клане: leader, coLeader, elder, member; null - без клана.</summary>
    public string? Role { get; set; }
    public int TotalDonations { get; set; }
    public int ChallengeMaxWins { get; set; }
    public CrPathOfLegend? LastPathOfLegend { get; set; }

    /// <summary>Значки игры: годы в игре, 12 побед в испытаниях, мастерство и т.д.</summary>
    public List<CrBadge> Badges { get; set; } = [];

    /// <summary>Достижения игры (раздел «Достижения»): до трёх звёзд каждое.</summary>
    public List<CrAchievement> Achievements { get; set; } = [];
}

/// <summary>Достижение из игры: звёзды, прогресс и что нужно сделать.</summary>
public class CrAchievement
{
    public required string Name { get; set; }
    public int Stars { get; set; }
    public int Value { get; set; }
    public int Target { get; set; }
    public string? Info { get; set; }
}

/// <summary>Значок профиля из игры (раздел «Значки»).</summary>
public class CrBadge
{
    public required string Name { get; set; }
    public int Level { get; set; }
    public int MaxLevel { get; set; }
    public int Progress { get; set; }
    public int Target { get; set; }
    public string? IconUrl { get; set; }
}

/// <summary>Результат сезона Пути Легенд (Path of Legends) — прямо из API.</summary>
public class CrPathOfLegend
{
    public int Trophies { get; set; }
    public int LeagueNumber { get; set; }
    public int Rank { get; set; }                    // 0 = вне топ-листа (API не вернул место)
}

/// <summary>Карта из текущей колоды игрока.</summary>
/// <summary>
/// Карта колоды. ВНИМАНИЕ: CR API отдаёт уровень ОТНОСИТЕЛЬНО редкости — у легендарки
/// максимум приходит как level=maxLevel=8, хотя в игре это 16-й уровень. Здесь Level уже
/// переведён в игровой: level + (максимум по всем картам − maxLevel этой карты).
/// </summary>
public class CrDeckCard
{
    /// <summary>Числовой id карты из игры — стабильный ключ, в отличие от имени.</summary>
    public int Id { get; set; }

    public required string Name { get; set; }
    public int Level { get; set; }        // игровой уровень (как в игре)
    public int MaxLevel { get; set; }     // потолок для этой карты, тоже в игровой шкале
    public string IconUrl { get; set; } = "";

    /// <summary>Эволюция разблокирована игроком (0 — нет).</summary>
    public int EvolutionLevel { get; set; }
    /// <summary>У карты вообще есть эволюция (0 — её не существует).</summary>
    public int MaxEvolutionLevel { get; set; }
    public string? EvoIconUrl { get; set; }

    /// <summary>
    /// Уровень в игровой шкале для карт из журнала боёв: там API отдаёт уровень
    /// относительно редкости (легендарка «5 из 8»), а игрок видит «14». 0 - неизвестен.
    /// </summary>
    public int GameLevel { get; set; }

    /// <summary>0 - обычная, 1 - эволюция, 2 - герой.</summary>
    public int Form { get; set; }

    public int? ElixirCost { get; set; }
}

/// <summary>
/// Одна сторона боя со всем, что журнал о ней знает: башни, кубки, клан, башенный
/// войска. Нужно отчёту о матче - «насколько близко было», «кто соперник».
/// </summary>
public record CrBattleSide(
    string Tag,
    string Name,
    string? ClanTag,
    string? ClanName,
    int? ClanBadgeId,
    int? StartingTrophies,
    int? TrophyChange,
    double? ElixirLeaked,
    int? KingHp,
    IReadOnlyList<int>? PrincessHp,
    int? GlobalRank,
    CrDeckCard? TowerTroop);

/// <inheritdoc cref="CrDeckCard"/>
public class CrCard
{
    public required string Name { get; set; }
    public int Level { get; set; }        // игровой уровень (как в игре)
    public int MaxLevel { get; set; }     // потолок для этой карты, тоже в игровой шкале
    public string IconUrl { get; set; } = "";

    /// <inheritdoc cref="CrDeckCard.EvolutionLevel"/>
    public int EvolutionLevel { get; set; }
    /// <inheritdoc cref="CrDeckCard.MaxEvolutionLevel"/>
    public int MaxEvolutionLevel { get; set; }
    public string? EvoIconUrl { get; set; }
}
