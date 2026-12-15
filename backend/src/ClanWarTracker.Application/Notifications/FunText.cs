namespace ClanWarTracker.Application.Notifications;

/// <summary>Тексты колеса удачи и наград от главы на языке клана.</summary>
public sealed record FunText(
    IReadOnlyDictionary<string, string> Awards,
    string WheelCaption, string WheelNoPrize, string AwardCaption, string AwardNote)
{
    public static FunText For(BotText t) =>
        ReferenceEquals(t, BotText.Uk) ? Uk : ReferenceEquals(t, BotText.En) ? En : Ru;

    /// <summary>Название награды с эмодзи; неизвестный вид - как есть.</summary>
    public string Award(string kind) => Awards.TryGetValue(kind, out var s) ? s : kind;

    public static readonly FunText Ru = new(new Dictionary<string, string>
    {
        ["wall"] = "🛡 Стена клана", ["sniper"] = "🎯 Снайпер", ["soul"] = "❤️ Душа клана", ["machine"] = "⚙️ Машина КВ",
        ["rocket"] = "🚀 Ракета недели", ["donor"] = "🎁 Щедрый донатер", ["comeback"] = "🔥 Камбэк недели", ["legend"] = "👑 Легенда клана",
    },
        "🎡 <b>Колесо удачи крутанулось!</b>\n\nПобедитель — {0} 🎉\n{1}",
        "Поздравляем!",
        "🏅 <b>{0}</b>\n\n{1} получает награду от {2}!",
        "\n\n«{0}»");

    public static readonly FunText Uk = new(new Dictionary<string, string>
    {
        ["wall"] = "🛡 Стіна клану", ["sniper"] = "🎯 Снайпер", ["soul"] = "❤️ Душа клану", ["machine"] = "⚙️ Машина КВ",
        ["rocket"] = "🚀 Ракета тижня", ["donor"] = "🎁 Щедрий донатер", ["comeback"] = "🔥 Камбек тижня", ["legend"] = "👑 Легенда клану",
    },
        "🎡 <b>Колесо удачі крутнулося!</b>\n\nПереможець — {0} 🎉\n{1}",
        "Вітаємо!",
        "🏅 <b>{0}</b>\n\n{1} отримує нагороду від {2}!",
        "\n\n«{0}»");

    public static readonly FunText En = new(new Dictionary<string, string>
    {
        ["wall"] = "🛡 Clan wall", ["sniper"] = "🎯 Sniper", ["soul"] = "❤️ Heart of the clan", ["machine"] = "⚙️ War machine",
        ["rocket"] = "🚀 Rocket of the week", ["donor"] = "🎁 Generous donor", ["comeback"] = "🔥 Comeback of the week", ["legend"] = "👑 Clan legend",
    },
        "🎡 <b>The lucky wheel has spun!</b>\n\nWinner — {0} 🎉\n{1}",
        "Congrats!",
        "🏅 <b>{0}</b>\n\n{1} gets an award from {2}!",
        "\n\n“{0}”");
}
