namespace ClanWarTracker.Application;

/// <summary>
/// Спрятанные разделы: бот сосредоточен на клановой войне, а тренажёр с фишками и
/// дуэли с турнирами - не про неё. Код остаётся (вернуть - поставить false), но бот
/// больше их не предлагает: ни в меню, ни в кнопках, ни в постах, ни в заданиях дня.
/// </summary>
public static class Retired
{
    public static readonly bool Trainer = true;
    public static readonly bool Duels = true;
}
