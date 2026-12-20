namespace ClanWarTracker.Application;

/// <summary>
/// Спрятанные разделы: бот сосредоточен на клановой войне, а дуэли с турнирами - не
/// про неё. Код остаётся (вернуть - поставить false), но бот больше их не предлагает:
/// ни в меню, ни в кнопках, ни в постах. Тренажёр с фишками удалён совсем.
/// </summary>
public static class Retired
{
    public static readonly bool Duels = true;
}
