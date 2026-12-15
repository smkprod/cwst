namespace ClanWarTracker.Application.Notifications;

/// <summary>Тексты челленджа внутри клана на языке клана.</summary>
public sealed record ClanChallengeText(
    string Badge, string ResultBadge, string RaceTitle, string GoalTitle, string Until, string Prize,
    string RaceRules, string GoalRules, string Announce,
    string RaceResult, string GoalDone, string GoalMissed, string GoalScore,
    string WinnerGain, string Players, string ClanGain, string GoalLabel, string Collected, string NoOne,
    string Culture)
{
    public static ClanChallengeText For(BotText t) =>
        ReferenceEquals(t, BotText.Uk) ? Uk : ReferenceEquals(t, BotText.En) ? En : Ru;

    public static readonly ClanChallengeText Ru = new(
        "Челлендж клана", "Итог челленджа", "Гонка за медали", "Цель клана: {0} медалей", "до {0}", "Приз: {0}",
        "Кто наберёт больше медалей КВ — тот и победил.", "Набираем всем кланом {0} медалей КВ.",
        "🏁 <b>Челлендж клана!</b>\n\n<b>{0}</b>\n{1}{2}\n⏰ До {3} (по Киеву)\n\nУчаствуют все автоматически — просто играй КВ. Таблица — в приложении.",
        "🏆 <b>Итог челленджа «{0}»</b>\n\n{1}{2}",
        "🎯 <b>Цель клана взята!</b> 🎉", "🎯 <b>Цель клана не взята</b>", "\nНабрали {0} из {1} медалей.",
        "медалей у победителя", "участвовали", "медалей клана", "цель", "набрали из {0}", "Никто не набрал медалей 🤷",
        "ru-RU");

    public static readonly ClanChallengeText Uk = new(
        "Челендж клану", "Підсумок челенджу", "Гонка за медалі", "Мета клану: {0} медалей", "до {0}", "Приз: {0}",
        "Хто набере більше медалей КВ — той і переміг.", "Набираємо всім кланом {0} медалей КВ.",
        "🏁 <b>Челендж клану!</b>\n\n<b>{0}</b>\n{1}{2}\n⏰ До {3} (за Києвом)\n\nБеруть участь усі автоматично — просто грай КВ. Таблиця — у застосунку.",
        "🏆 <b>Підсумок челенджу «{0}»</b>\n\n{1}{2}",
        "🎯 <b>Мету клану взято!</b> 🎉", "🎯 <b>Мету клану не взято</b>", "\nНабрали {0} з {1} медалей.",
        "медалей у переможця", "брали участь", "медалей клану", "мета", "набрали з {0}", "Ніхто не набрав медалей 🤷",
        "uk-UA");

    public static readonly ClanChallengeText En = new(
        "Clan challenge", "Challenge results", "Medal race", "Clan goal: {0} medals", "until {0}", "Prize: {0}",
        "Whoever earns the most war medals wins.", "The whole clan collects {0} war medals together.",
        "🏁 <b>Clan challenge!</b>\n\n<b>{0}</b>\n{1}{2}\n⏰ Until {3} (Kyiv time)\n\nEveryone takes part automatically — just play war. Standings are in the app.",
        "🏆 <b>Challenge results: “{0}”</b>\n\n{1}{2}",
        "🎯 <b>Clan goal reached!</b> 🎉", "🎯 <b>Clan goal missed</b>", "\nCollected {0} of {1} medals.",
        "medals by the winner", "took part", "clan medals", "goal", "collected of {0}", "Nobody earned medals 🤷",
        "en-US");
}
