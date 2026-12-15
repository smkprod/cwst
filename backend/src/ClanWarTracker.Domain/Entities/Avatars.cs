namespace ClanWarTracker.Domain.Entities;

/// <summary>Набор аватаров игроков: ключ - имя картинки (frontend/public/av, Api/Assets/av).</summary>
public static class Avatars
{
    public static readonly string[] Keys =
        ["king", "barbarian", "archer", "pekka", "skeleton", "goblin", "golem", "ewiz", "hog", "babydragon", "witch", "minipekka"];

    /// <summary>Ключ из набора или null: чужое значение в базу не пускаем.</summary>
    public static string? Normalize(string? key) =>
        key is not null && Keys.Contains(key, StringComparer.OrdinalIgnoreCase) ? key.ToLowerInvariant() : null;
}
