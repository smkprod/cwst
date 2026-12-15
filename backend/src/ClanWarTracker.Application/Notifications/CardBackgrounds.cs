namespace ClanWarTracker.Application.Notifications;

/// <summary>
/// Какой фон у какой картинки в чате. Фоны - арты из приложения (Assets/bg на сервере
/// картинок): у итога дня свой на каждый день и клан, у напоминания и награды - свои,
/// чтобы сообщения бота в ленте не сливались в одно. Зимой часть итогов - на новогодней сцене.
/// </summary>
public static class CardBackgrounds
{
    public static readonly string[] Rotation =
        ["arena", "kingdom", "sky", "kingdomSun", "ice", "kingdom2", "lava", "night", "sunset", "kingdomFire"];

    public const string Week = "kingdomSun";
    public const string Colosseum = "kingdomFire";
    public const string Reminder = "night";
    public const string FinalCall = "lava";
    public const string Wheel = "sky";
    public const string Award = "kingdom2";
    public const string Winter = "winter";

    /// <summary>Новогодний сезон: весь декабрь и до 14 января.</summary>
    public static bool IsWinter(DateTime utc) => utc.Month == 12 || (utc.Month == 1 && utc.Day <= 14);

    /// <summary>Фон итога дня: меняется день ото дня и у соседних кланов разный.</summary>
    public static string Day(int clanId, int dayNumber, DateTime utc)
    {
        var seed = Math.Abs(clanId * 7 + dayNumber);
        if (IsWinter(utc) && seed % 2 == 0) return Winter;
        return Rotation[seed % Rotation.Length];
    }

    /// <summary>Фон события вне сезона - свой; зимой - новогодний.</summary>
    public static string Seasonal(string key, DateTime utc) => IsWinter(utc) ? Winter : key;
}
