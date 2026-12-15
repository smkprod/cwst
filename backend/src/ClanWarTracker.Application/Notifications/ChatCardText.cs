namespace ClanWarTracker.Application.Notifications;

/// <summary>Подписи картинок-событий в чате (напоминание, колесо, награда) на языке клана.</summary>
public sealed record ChatCardText(
    string Mvp, string ReminderBadge, string FinalBadge, string TimeLeft, string NotDone,
    string DecksLeft, string Done, string Linked,
    string WheelBadge, string Winner, string WheelPrize, string WheelPool,
    string AwardBadge, string AwardBy)
{
    public static ChatCardText For(BotText t) =>
        ReferenceEquals(t, BotText.Uk) ? Uk : ReferenceEquals(t, BotText.En) ? En : Ru;

    public static readonly ChatCardText Ru = new("MVP", "Напоминание", "Последний звонок", "До конца дня {0} ч {1} мин",
        "ещё не доиграли", "колод осталось", "доиграли 4/4", "отмечены ниже",
        "Колесо удачи", "Победитель", "Приз: {0}", "Крутили среди {0} игроков",
        "Награда от главы", "Вручил(а): {0}");
    public static readonly ChatCardText Uk = new("MVP", "Нагадування", "Останній дзвінок", "До кінця дня {0} год {1} хв",
        "ще не дограли", "колод лишилось", "дограли 4/4", "відмічені нижче",
        "Колесо удачі", "Переможець", "Приз: {0}", "Крутили серед {0} гравців",
        "Нагорода від глави", "Вручив(ла): {0}");
    public static readonly ChatCardText En = new("MVP", "Reminder", "Final call", "{0} h {1} min left today",
        "still to play", "decks left", "played 4/4", "tagged below",
        "Lucky wheel", "Winner", "Prize: {0}", "Spun among {0} players",
        "Leader's award", "Given by {0}");
}
