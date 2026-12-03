namespace ClanWarTracker.Application.DTOs;

/// <summary>Детальная сводка сервиса для панели владельца.</summary>
public record OwnerStatsDto(
    // Кланы
    int TotalClans,
    int ChatsWithBot,
    int ActiveClans7d,          // есть свежие снимки войны за неделю
    int SilentClans,            // подключены, но данных за неделю нет

    // Пользователи
    int TotalLinkedUsers,
    int UsersWithClan,
    int UsersWithoutClan,
    int UsersWithUsername,      // сколько можно тегнуть в чате
    int UsersReachableByDm,     // сколько дойдёт до ЛС: остальным бот писать первым не может
    int InvitedUsers,           // пришли по реферальной ссылке

    // Рост (только по записям с известной датой — старые не считаем)
    int NewClans7d,
    int NewClans30d,
    int NewUsers7d,
    int NewUsers30d,
    int ClansWithKnownDate,     // честность: по скольким кланам дата вообще есть
    int UsersWithKnownDate,

    // Вовлечённость
    int Respects7d,
    double AvgLinkedPerClan,

    // Задания дня (день по Киеву)
    int QuestsStartedToday,     // открыли задания сегодня
    int QuestsCompletedToday,   // закрыли все три
    int QuestStreak3,           // живая серия от 3 дней
    int QuestStreak7,           // от 7 дней
    int QuestPlusDays30,        // дней Плюса выдано за серии за 30 дней

    /// <summary>Приход по дням за последние 90 суток, от старых к свежим, без пропусков.</summary>
    IReadOnlyList<SignupPointDto> Signups,
    // Разные люди за 30 и 90 дней - не сумма дневных столбиков
    int ActiveUnique30 = 0, int ActingUnique30 = 0, int ActiveUnique90 = 0, int ActingUnique90 = 0);

/// <summary>
/// Сколько пришло за один день. Дни с нулями тоже присутствуют: без них график
/// сжался бы в сплошную линию и соврал бы про темп.
/// </summary>
public record SignupPointDto(
    DateOnly Date,
    int Users,          // привязалось новых игроков
    int Clans,          // подключилось новых кланов
    int Active,         // заходило в приложение
    int Acting);        // из них что-то сделало, а не только посмотрело

/// <summary>Строка списка кланов в панели владельца.</summary>
public record OwnerClanDto(
    int Id,
    string ClanTag,
    string Name,
    int LinkedPlayers,
    bool HasChat,
    DateTime? CreatedAtUtc,
    DateTime? LastActivityUtc,  // последний снимок войны
    bool IsActive);             // активность за последнюю неделю

/// <summary>Детали клана: с кем связаться и что происходит.</summary>
public record OwnerClanDetailDto(
    int Id,
    string ClanTag,
    string Name,
    long TelegramChatId,
    int? TelegramMessageThreadId,
    DateTime? CreatedAtUtc,
    DateTime? LastActivityUtc,
    int ClanMemberCount,        // всего в клане по данным CR (0 — API недоступен)
    List<OwnerMemberDto> Members);

public record OwnerMemberDto(
    string PlayerTag,
    string Name,
    string? TelegramUsername,   // без @; null — не задан
    long? TelegramUserId,
    string? Role,               // "leader" | "coLeader" | "elder" | "member" | null
    bool IsLeader,              // лидер или соруководитель — с кем говорить о клане
    DateTime? LinkedAtUtc);
