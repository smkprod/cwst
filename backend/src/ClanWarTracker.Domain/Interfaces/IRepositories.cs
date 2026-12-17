using ClanWarTracker.Domain.Entities;

namespace ClanWarTracker.Domain.Interfaces;

public interface IClanRepository
{
    Task<Clan?> GetByChatIdAsync(long chatId, CancellationToken ct = default);
    Task<Clan?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<Clan?> GetByTagAsync(string clanTag, CancellationToken ct = default);
    Task<List<Clan>> GetAllAsync(CancellationToken ct = default);
    Task AddAsync(Clan clan, CancellationToken ct = default);
    /// <summary>Удаляет клан вместе с игроками и снапшотами (каскад в БД).</summary>
    Task RemoveAsync(Clan clan, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IPlayerRepository
{
    Task<Player?> GetByTelegramIdAsync(long telegramUserId, CancellationToken ct = default);
    Task<List<Player>> GetByClanIdAsync(int clanId, CancellationToken ct = default);

    /// <summary>
    /// Запись по тегу, за которой ещё не стоит Telegram-аккаунт, — то есть заготовка,
    /// созданная лидером через /bind. Нужна, чтобы игрок, привязавшийся сам, занял её,
    /// а не завёл вторую строку на тот же тег.
    /// </summary>
    Task<Player?> GetUnclaimedByTagAsync(string playerTag, CancellationToken ct = default);
    /// <summary>
    /// Все игроки, привязавшие Telegram (/link), с загруженным кланом.
    ///
    /// Читается БЕЗ отслеживания: список используют витрины, и держать полсотни
    /// сущностей в контексте ради чтения незачем. Менять полученные отсюда записи
    /// нельзя — SaveChanges их не увидит; для изменения бери GetByTagAsync.
    /// </summary>
    Task<List<Player>> GetAllLinkedAsync(CancellationToken ct = default);

    /// <summary>Telegram-id игроков, у которых сейчас идёт спонсорство. Только id, без строк игроков.</summary>
    Task<List<long>> SponsorTelegramIdsAsync(DateTime utcNow, CancellationToken ct = default);

    /// <summary>Кланы, у которых сейчас есть спонсор, - у них включён Клан Про.</summary>
    Task<HashSet<int>> SponsoredClanIdsAsync(DateTime utcNow, CancellationToken ct = default);

    /// <summary>
    /// Игрок по тегу — отслеживаемый, то есть пригодный к изменению.
    ///
    /// Нужен отдельно от GetAllLinkedAsync именно поэтому: тот отдаёт отсоединённые
    /// записи, и правка в них тихо теряется при сохранении.
    /// </summary>
    Task<Player?> GetByTagAsync(string playerTag, CancellationToken ct = default);

    /// <summary>
    /// Игрок по номеру строки — отслеживаемый.
    ///
    /// Точнее тега: тег не уникален, у игрока по строке на каждый клан, где он
    /// бывал. Где известна конкретная строка (счёт на оплату), искать надо по ней.
    /// </summary>
    Task<Player?> GetByIdAsync(int id, CancellationToken ct = default);
    Task AddAsync(Player player, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>
/// Журнал отправленных уведомлений — чтобы рестарт воркера не превращался в повторную
/// рассылку. См. SentNotification.
/// </summary>
public interface ISentNotificationRepository
{
    /// <summary>Ключи этого вида, отправленные позже указанного момента.</summary>
    Task<HashSet<string>> GetKeysAsync(string kind, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Записывает отметку. Повторная запись того же ключа игнорируется.</summary>
    Task AddAsync(string kind, string key, CancellationToken ct = default);

    /// <summary>
    /// Занять отметку ДО отправки: true - она наша и сообщение можно слать; false -
    /// её уже занял другой проход (вторая копия воркера, проход до перезапуска).
    /// Уникальный индекс делает это атомарным даже между процессами.
    /// </summary>
    Task<bool> TryClaimAsync(string kind, string key, CancellationToken ct = default);

    /// <summary>Вернуть занятую отметку, если отправить не вышло, - следующий проход попробует снова.</summary>
    Task ReleaseAsync(string kind, string key, CancellationToken ct = default);

    /// <summary>Удаляет отметки старше указанной даты — таблица не должна расти вечно.</summary>
    Task PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken ct = default);
}

public interface IWarSnapshotRepository
{
    /// <summary>Вставка или обновление снимка по ключу (ClanId, SeasonId, SectionIndex, PeriodIndex).</summary>
    Task UpsertAsync(WarSnapshot snapshot, CancellationToken ct = default);

    /// <summary>Снимки клана за последние N недель (с игроками), новые — первыми.</summary>
    Task<List<WarSnapshot>> GetByClanAsync(int clanId, int weeks, CancellationToken ct = default);

    /// <summary>Недели клана, уже подтверждённые журналом войн (Source = "log", медали есть). Без игроков.</summary>
    Task<List<(int SeasonId, int SectionIndex)>> GetVerifiedWeeksAsync(int clanId, CancellationToken ct = default);

    /// <summary>Все снимки клана за конкретный сезон (с игроками).</summary>
    Task<List<WarSnapshot>> GetBySeasonAsync(int clanId, int seasonId, CancellationToken ct = default);

    /// <summary>Последний сезон, по которому есть данные. null — снимков ещё нет.</summary>
    Task<int?> GetLatestSeasonIdAsync(int clanId, CancellationToken ct = default);

    /// <summary>Все сезоны клана с данными, новые — первыми (для архива прошлых сезонов).</summary>
    Task<List<int>> GetSeasonIdsAsync(int clanId, CancellationToken ct = default);

    /// <summary>
    /// Время последнего снимка по каждому клану (панель владельца: живой ли клан).
    /// Одним запросом, чтобы не дёргать БД по клану.
    /// </summary>
    Task<Dictionary<int, DateTime>> GetLastCapturedByClanAsync(CancellationToken ct = default);

    /// <summary>Один снимок по полному ключу (с игроками). null — не снимали.</summary>
    Task<WarSnapshot?> GetSnapshotAsync(int clanId, int seasonId, int sectionIndex, int periodIndex,
        CancellationToken ct = default);

    /// <summary>
    /// История игрока по всем кланам сервиса: финальный снимок каждой недели,
    /// где игрок участвовал (новые недели первыми). Snapshot и Clan загружены.
    /// </summary>
    Task<List<PlayerWarSnapshot>> GetPlayerHistoryAsync(string playerTag, int weeks,
        CancellationToken ct = default);

    /// <summary>
    /// То же, что GetPlayerHistoryAsync, но для набора игроков сразу
    /// (глобальный топ): до N последних недель на каждого игрока.
    /// </summary>
    Task<List<PlayerWarSnapshot>> GetPlayersHistoryAsync(IReadOnlyCollection<string> playerTags, int weeks,
        CancellationToken ct = default);

    /// <summary>Самый свежий сезон с данными по всему сервису. null — снимков нет совсем.</summary>
    Task<int?> GetLatestSeasonIdAnyClanAsync(CancellationToken ct = default);

    /// <summary>
    /// Снимки сезона по всем кланам сразу — для Аллеи славы, которая сравнивает
    /// игроков и кланы между собой, а не внутри одного клана.
    /// </summary>
    Task<List<WarSnapshot>> GetSeasonAcrossClansAsync(int seasonId, CancellationToken ct = default);
}

public interface IWarBattleRepository
{
    /// <summary>Время последнего сохранённого боя игрока — чтобы не перезаписывать старое. null — боёв нет.</summary>
    Task<DateTime?> GetLastBattleTimeAsync(int clanId, string playerTag, CancellationToken ct = default);

    /// <summary>Бои клана за конкретную неделю (сезон+секция), новые первыми.</summary>
    Task<List<WarBattle>> GetByWeekAsync(int clanId, int seasonId, int sectionIndex, CancellationToken ct = default);

    /// <summary>
    /// Бои клана начиная с указанного момента, новые первыми. Нужны карточке дисциплины:
    /// она смотрит на привычки за несколько недель, а не за одну.
    /// </summary>
    Task<List<WarBattle>> GetSinceAsync(int clanId, DateTime sinceUtc, CancellationToken ct = default);

    Task AddRangeAsync(IEnumerable<WarBattle> battles, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Ход военного дня кланов гонки для «Разведки+» (см. RaceTick).</summary>
public interface IRaceTickRepository
{
    /// <summary>Записать окно клана: в том же получасе - перезаписать.</summary>
    Task UpsertTickAsync(RaceTick tick, CancellationToken ct = default);

    /// <summary>
    /// Обновить дни игроков клана по свежему составу гонки: колоды, медали и время,
    /// когда колоды прибавились. Пишутся только те, кто за неделю сыграл хоть раз.
    /// </summary>
    Task UpsertPlayerDaysAsync(string clanTag, int seasonId, int sectionIndex, int dayIndex,
        IReadOnlyList<RaceClanPlayer> players, DateTime utcNow, CancellationToken ct = default);

    Task<List<RaceTick>> GetTicksAsync(IReadOnlyCollection<string> clanTags, DateTime sinceUtc, CancellationToken ct = default);

    Task<List<RacePlayerDay>> GetPlayerDaysAsync(IReadOnlyCollection<string> clanTags, int seasonId, int sectionIndex,
        CancellationToken ct = default);

    /// <summary>Удалить всё старше указанного момента.</summary>
    Task PruneAsync(DateTime beforeUtc, CancellationToken ct = default);
}

/// <summary>Ответы на опрос «что добавить» (см. FeedbackAnswer).</summary>
public interface IFeedbackRepository
{
    /// <summary>Ответ человека - отслеживаемый. null - не отвечал.</summary>
    Task<FeedbackAnswer?> GetAsync(long telegramUserId, CancellationToken ct = default);

    Task AddAsync(FeedbackAnswer answer, CancellationToken ct = default);

    /// <summary>Все ответы, свежие первыми - для панели.</summary>
    Task<List<FeedbackAnswer>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Кто уже ответил - только id.</summary>
    Task<HashSet<long>> AnsweredIdsAsync(CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Шаги к покупке: увидел предложение, нажал «Купить» (см. FunnelEvent).</summary>
public interface IFunnelRepository
{
    /// <summary>Отметить шаг. Идемпотентно: строка на человека, день, товар, шаг и место.</summary>
    Task AddAsync(FunnelEvent e, CancellationToken ct = default);

    /// <summary>Шаги с указанного дня - для воронки в панели.</summary>
    Task<List<FunnelEvent>> GetSinceAsync(string sinceDayUtc, CancellationToken ct = default);

    /// <summary>Самый ранний день с отметками. null - отметок ещё не было.</summary>
    Task<string?> FirstDayAsync(CancellationToken ct = default);
}

/// <summary>Журнал активных дней: кто заходил и что-то делал в конкретную дату.</summary>
/// <summary>Заходы в Mini App с источником - какие кнопки приводят людей (см. AppOpen).</summary>
public interface IAppOpenRepository
{
    /// <summary>Отметить заход. Идемпотентно: строка на человека, день, источник и раздел.</summary>
    Task AddAsync(AppOpen open, CancellationToken ct = default);

    /// <summary>Заходы с указанного дня - для сводки по источникам.</summary>
    Task<List<AppOpen>> GetSinceAsync(string sinceDayUtc, CancellationToken ct = default);
}

public interface IActivityRepository
{
    /// <summary>
    /// Отмечает, что игрок сегодня был. isAction — было ли это изменяющее действие
    /// (пинок, респект, ответ в игре), а не просто открытие приложения.
    /// Идемпотентно: строка на человека в день.
    /// </summary>
    Task TouchAsync(int playerId, string dayUtc, bool isAction, CancellationToken ct = default);

    /// <summary>
    /// Сколько людей было активно в каждый день начиная с указанной даты:
    /// (день → сколько заходило, сколько что-то делало).
    /// </summary>
    Task<Dictionary<string, (int Active, int Acting)>> GetDailyAsync(string sinceDayUtc, CancellationToken ct = default);

    /// <summary>
    /// Сколько РАЗНЫХ людей заходило и что-то делало начиная с даты. Не сумма дневных:
    /// человек, заходивший десять дней, здесь один, а в сумме по дням - десять.
    /// Человек - аккаунт Telegram (у одного бывает несколько строк игрока).
    /// </summary>
    Task<(int Active, int Acting)> CountUniqueAsync(string sinceDayUtc, CancellationToken ct = default);

    /// <summary>Все дни активности всех игроков (игрок, день) - для удержания: кто возвращается.</summary>
    Task<List<(int PlayerId, string DayUtc)>> GetAllDaysAsync(CancellationToken ct = default);
}

/// <summary>Ежедневные снимки мирового топа по кубкам.</summary>
public interface ITopPlayerRepository
{
    /// <summary>Есть ли уже снимок за этот день — чтобы не собирать тысячу профилей дважды.</summary>
    Task<bool> HasDayAsync(string dayUtc, CancellationToken ct = default);

    /// <summary>Записывает снимок дня целиком, заменяя прежний за ту же дату.</summary>
    Task ReplaceDayAsync(string dayUtc, IReadOnlyList<TopPlayer> rows, CancellationToken ct = default);

    /// <summary>Снимок за конкретный день, по возрастанию места. Пусто — снимка нет.</summary>
    Task<List<TopPlayer>> GetDayAsync(string dayUtc, CancellationToken ct = default);

    /// <summary>Самая свежая дата, за которую есть снимок. null — снимков нет вовсе.</summary>
    Task<string?> LatestDayAsync(CancellationToken ct = default);

    /// <summary>Даты снимков, новые первыми — для выбора «неделю назад».</summary>
    Task<List<string>> DaysAsync(int limit, CancellationToken ct = default);

    /// <summary>Строка игрока в снимке за день. null — в тот день его в топе не было.</summary>
    Task<TopPlayer?> FindAsync(string dayUtc, string playerTag, CancellationToken ct = default);

    /// <summary>Удаляет снимки старше дня: по тысяче строк в сутки таблица иначе растёт вечно.</summary>
    Task<int> PurgeBeforeAsync(string dayUtc, CancellationToken ct = default);
}

public interface IPlayerBattleRepository
{
    /// <summary>
    /// Дописывает бои, которых ещё нет (ключ - игрок и время боя), и возвращает,
    /// сколько добавлено. Журнал API перекрывается с прошлым чтением почти целиком.
    /// </summary>
    Task<int> AddNewAsync(string playerTag, IReadOnlyList<PlayerBattle> battles, CancellationToken ct = default);

    /// <summary>Бои игрока начиная с момента, по времени.</summary>
    Task<List<PlayerBattle>> GetSinceAsync(string playerTag, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Бои нескольких игроков за период - для таблицы челленджа, одним запросом.</summary>
    Task<List<PlayerBattle>> GetForTagsBetweenAsync(
        IReadOnlyCollection<string> playerTags, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);

    /// <summary>Бой по номеру. null - такого нет (или стёрт за давностью).</summary>
    Task<PlayerBattle?> GetAsync(int id, CancellationToken ct = default);

    /// <summary>Стирает бои старше момента. Возвращает, сколько стёрто.</summary>
    Task<int> PurgeOlderThanAsync(DateTime utc, CancellationToken ct = default);
}

public interface ITiltAlertRepository
{
    Task AddAsync(TiltAlert alert, CancellationToken ct = default);

    /// <summary>Сигнал по номеру — отслеживаемый. null — такого нет.</summary>
    Task<TiltAlert?> GetAsync(int id, CancellationToken ct = default);

    /// <summary>Сигналы человека без итога захода — отслеживаемые.</summary>
    Task<List<TiltAlert>> GetOpenAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>Сигналы человека с момента — для «пауза работает» и счётчиков за день.</summary>
    Task<List<TiltAlert>> GetSinceAsync(long telegramUserId, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Все сигналы с момента — для панели владельца.</summary>
    Task<List<TiltAlert>> GetAllSinceAsync(DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>У кого есть сигналы без итога захода — их надо дописать, даже если Плюс уже кончился.</summary>
    Task<List<long>> UsersWithOpenAsync(CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IMetaRepository
{
    /// <summary>
    /// Записывает мету дня целиком, заменяя прежнюю за ту же дату, и стирает дни
    /// старше <paramref name="keepFromDayUtc"/>.
    /// </summary>
    Task ReplaceDayAsync(
        string dayUtc,
        IReadOnlyList<MetaDeckDay> decks,
        IReadOnlyList<MetaMatchupDay> matchups,
        string keepFromDayUtc,
        CancellationToken ct = default,
        IReadOnlyList<MetaBattle>? battles = null);

    /// <summary>Бои топа за дни начиная с <paramref name="fromDayUtc"/> включительно.</summary>
    Task<List<MetaBattle>> GetBattlesSinceAsync(string fromDayUtc, CancellationToken ct = default);

    /// <summary>Колоды за дни начиная с <paramref name="fromDayUtc"/> включительно.</summary>
    Task<List<MetaDeckDay>> GetDecksSinceAsync(string fromDayUtc, CancellationToken ct = default);

    /// <summary>Пары «карта против карты» за дни начиная с <paramref name="fromDayUtc"/>.</summary>
    Task<List<MetaMatchupDay>> GetMatchupsSinceAsync(string fromDayUtc, CancellationToken ct = default);

    /// <summary>Самый свежий день с метой. null — меты ещё нет.</summary>
    Task<string?> LatestDayAsync(CancellationToken ct = default);

    /// <summary>Колоды за окно, сложенные по дням в базе (DayUtc в ответе - начало окна).</summary>
    Task<List<MetaDeckDay>> GetDeckTotalsSinceAsync(string fromDayUtc, CancellationToken ct = default);

    /// <summary>Пары «карта против карты» за окно, сложенные по дням в базе.</summary>
    Task<List<MetaMatchupDay>> GetMatchupTotalsSinceAsync(string fromDayUtc, CancellationToken ct = default);
}

public interface IRespectRepository
{
    /// <summary>Респект игрока за конкретный день (лимит «1 в сутки»). null — ещё не давал.</summary>
    Task<Respect?> GetByGiverAndDayAsync(string fromPlayerTag, string dayUtc, CancellationToken ct = default);

    /// <summary>Респекты клана за день (для «топа респектов дня»).</summary>
    Task<List<Respect>> GetByClanAndDayAsync(int clanId, string dayUtc, CancellationToken ct = default);

    /// <summary>Сколько респектов получил игрок: всего и начиная с указанного момента.</summary>
    Task<(int Total, int Since)> CountForPlayerAsync(string toPlayerTag, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Сколько респектов роздано по всему сервису с указанного момента.</summary>
    Task<int> CountSinceAsync(DateTime sinceUtc, CancellationToken ct = default);

    Task AddAsync(Respect respect, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IGameTournamentRepository
{
    /// <summary>Все отслеживаемые игровые турниры, новые — первыми.</summary>
    Task<List<GameTournament>> GetAllAsync(CancellationToken ct = default);
    Task<GameTournament?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<GameTournament?> GetByTagAsync(string tournamentTag, CancellationToken ct = default);
    Task AddAsync(GameTournament tournament, CancellationToken ct = default);
    Task RemoveAsync(GameTournament tournament, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IRecruitmentRepository
{
    Task<RecruitmentProfile?> GetByPlayerTagAsync(string playerTag, CancellationToken ct = default);
    Task<List<RecruitmentProfile>> GetActiveAsync(CancellationToken ct = default);
    Task UpsertAsync(RecruitmentProfile profile, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface ITournamentRepository
{
    /// <summary>Турнир с загруженными участниками и матчами (с навигацией на участников матча).</summary>
    Task<Tournament?> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>Турниры, ещё не завершённые и не отменённые (для вкладки "Турниры"), новые — первыми.</summary>
    Task<List<Tournament>> GetActiveAsync(CancellationToken ct = default);

    Task AddAsync(Tournament tournament, CancellationToken ct = default);

    /// <summary>
    /// Атомарно проверяет лимит активных турниров создателя и, если он не превышен,
    /// добавляет турнир и сохраняет — в одной сериализуемой транзакции. Возвращает false,
    /// если лимит уже достигнут (в т.ч. из-за гонки одновременных запросов — против спама).
    /// </summary>
    Task<bool> TryAddWithinActiveLimitAsync(Tournament tournament, long creatorTelegramUserId,
        int maxActive, CancellationToken ct = default);

    /// <summary>
    /// Завершённые турниры, свежие первыми: история. Отменённые не показываем —
    /// это не событие, а его отсутствие.
    /// </summary>
    Task<List<Tournament>> GetFinishedAsync(int limit, CancellationToken ct = default);

    /// <summary>
    /// Турниры, где есть что закрывать автоматически: сетка собрана или идёт игра,
    /// автозачёт не выключен. С матчами и участниками — они нужны сразу.
    /// </summary>
    Task<List<Tournament>> GetForAutoResultsAsync(CancellationToken ct = default);

    /// <summary>Турнир по ключу виджетов OBS - с участниками и матчами.</summary>
    Task<Tournament?> GetByOverlayKeyAsync(string key, CancellationToken ct = default);

    /// <summary>Турниры создателя, новые первыми - для «Студии» блогера.</summary>
    Task<List<Tournament>> GetByCreatorAsync(long creatorTelegramUserId, int limit, CancellationToken ct = default);

    /// <summary>История участия игрока: его записи участника с загруженным турниром, новые — первыми.</summary>
    Task<List<TournamentParticipant>> GetPlayerHistoryAsync(string playerTag, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IServiceModeratorRepository
{
    /// <summary>Все модераторы, новые — первыми. Список короткий, страниц не нужно.</summary>
    Task<List<ServiceModerator>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Найти модератора по тому, что известно о вошедшем: сперва по числовому id,
    /// и только если он ещё ни за кем не закреплён — по юзернейму.
    /// </summary>
    Task<ServiceModerator?> FindAsync(long telegramUserId, string? username, CancellationToken ct = default);

    /// <summary>Запись по id — отслеживаемая, то есть пригодная к удалению.</summary>
    Task<ServiceModerator?> GetByIdAsync(int id, CancellationToken ct = default);

    Task AddAsync(ServiceModerator moderator, CancellationToken ct = default);
    Task RemoveAsync(ServiceModerator moderator, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IServiceSettingRepository
{
    /// <summary>Значение по ключу. null — настройку не трогали, действует умолчание.</summary>
    Task<string?> GetAsync(string key, CancellationToken ct = default);

    /// <summary>Записать значение, создав запись при первом сохранении.</summary>
    Task SetAsync(string key, string value, CancellationToken ct = default);
}

public interface IAcquisitionRepository
{
    /// <summary>Откуда пришёл этот человек. null — пришёл без метки.</summary>
    Task<Acquisition?> GetAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>
    /// Записать источник, если у человека его ещё нет. Первый источник выигрывает.
    /// Сохраняет сам.
    /// </summary>
    /// <returns>true — записано, false — источник уже был.</returns>
    Task<bool> AddIfNewAsync(Acquisition acquisition, CancellationToken ct = default);

    /// <summary>Отметить шаг «привязал тег». Нет записи или уже отмечено — ничего не делает.</summary>
    Task MarkLinkedAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>Отметить шаг «подключил клан». Нет записи или уже отмечено — ничего не делает.</summary>
    Task MarkClanConnectedAsync(long telegramUserId, CancellationToken ct = default);

    Task<List<Acquisition>> GetAllAsync(CancellationToken ct = default);
}

public interface ICampaignRepository
{
    Task<List<Campaign>> GetAllAsync(CancellationToken ct = default);
    Task<bool> CodeExistsAsync(string code, CancellationToken ct = default);
    Task AddAsync(Campaign campaign, CancellationToken ct = default);
}

public interface ISponsorPaymentRepository
{
    /// <summary>Этот платёж уже учтён — повторная доставка от Telegram.</summary>
    Task<bool> ExistsAsync(string telegramChargeId, CancellationToken ct = default);

    Task AddAsync(SponsorPayment payment, CancellationToken ct = default);

    /// <summary>Последние оплаты, свежие первыми — для панели владельца.</summary>
    Task<List<SponsorPayment>> GetRecentAsync(int limit, CancellationToken ct = default);

    /// <summary>Сколько звёзд пришло за всё время.</summary>
    Task<long> TotalStarsAsync(CancellationToken ct = default);

    /// <summary>Все оплаты — для воронки кампаний: кто из пришедших по ним заплатил.</summary>
    Task<List<SponsorPayment>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Платёж по номеру — отслеживаемый, для отметки о возврате. null — такого нет.</summary>
    Task<SponsorPayment?> GetByChargeAsync(string telegramChargeId, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IEntitlementRepository
{
    /// <summary>
    /// До какого момента у человека есть доступ к товару: самый поздний срок среди
    /// не отозванных выдач. null — выдач не было вовсе.
    /// </summary>
    Task<DateTime?> UntilAsync(long telegramUserId, string sku, CancellationToken ct = default);

    /// <summary>Последняя не отозванная выдача — чтобы сказать, откуда доступ (триал, покупка).</summary>
    Task<Entitlement?> LatestAsync(long telegramUserId, string sku, CancellationToken ct = default);

    /// <summary>Был ли уже триал у этого аккаунта или у этого тега.</summary>
    Task<bool> HadTrialAsync(long telegramUserId, string? playerTag, string sku, CancellationToken ct = default);

    Task AddAsync(Entitlement entitlement, CancellationToken ct = default);

    /// <summary>Выдачи по номеру платежа — отслеживаемые, для отзыва при возврате.</summary>
    Task<List<Entitlement>> GetByChargeAsync(string chargeId, CancellationToken ct = default);

    /// <summary>У кого доступ действует прямо сейчас.</summary>
    Task<List<long>> ActiveUsersAsync(string sku, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>Последние выдачи, свежие первыми — для панели владельца.</summary>
    Task<List<Entitlement>> GetRecentAsync(int limit, CancellationToken ct = default);

    /// <summary>Все выдачи товара — для статистики продаж и конверсии триала.</summary>
    Task<List<Entitlement>> GetAllAsync(string sku, CancellationToken ct = default);

    /// <summary>Сколько бесплатных подарочных недель человек раздал с указанного момента.</summary>
    Task<int> CountFreeGiftsSinceAsync(long giverTelegramUserId, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Сколько дней доступа человек получил из этого источника с указанного момента (лимит наград).</summary>
    Task<int> SumDaysSinceAsync(long telegramUserId, string source, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>
    /// Выдачи, срок которых кончается в окне, без напоминания - отслеживаемые.
    /// Вызывающий сам проверяет, что это последний срок человека.
    /// </summary>
    Task<List<Entitlement>> GetEndingAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IQuestRepository
{
    /// <summary>День человека - отслеживаемый. null - заданий на этот день ему ещё не выдавали.</summary>
    Task<QuestDay?> GetAsync(long telegramUserId, string day, CancellationToken ct = default);

    /// <summary>
    /// Заводит день. Если такой уже завёл параллельный запрос - возвращает тот,
    /// отслеживаемый: задания одного дня у человека одни.
    /// </summary>
    Task<QuestDay> AddAsync(QuestDay day, CancellationToken ct = default);

    /// <summary>Дни человека с даты (включительно), без отслеживания - для лучшей серии.</summary>
    Task<List<QuestDay>> GetForUserSinceAsync(long telegramUserId, string fromDay, CancellationToken ct = default);

    /// <summary>Дни клана за указанные даты, без отслеживания - «в клане сегодня закрыли».</summary>
    Task<List<QuestDay>> GetForClanAsync(int clanId, IReadOnlyCollection<string> days, CancellationToken ct = default);

    /// <summary>Все дни за указанные даты - отслеживаемые: вечерний проход их дозакрывает.</summary>
    Task<List<QuestDay>> GetByDaysAsync(IReadOnlyCollection<string> days, CancellationToken ct = default);

    /// <summary>Сколько дней Плюса выдано за серии с даты (включительно) - для панели.</summary>
    Task<int> RewardDaysSinceAsync(string fromDay, CancellationToken ct = default);

    Task PruneAsync(string beforeDay, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Недели КВ игроков из журналов войн - в том числе в чужих кланах.</summary>
public interface IRaceLogRepository
{
    /// <summary>Какие недели этих кланов уже записаны: (тег клана, сезон, неделя).</summary>
    Task<HashSet<(string ClanTag, int SeasonId, int SectionIndex)>> KnownWeeksAsync(
        IReadOnlyCollection<string> clanTags, CancellationToken ct = default);

    Task AddRangeAsync(IReadOnlyCollection<RaceLogPlayerWeek> rows, CancellationToken ct = default);

    /// <summary>Недели игрока, свежие первыми.</summary>
    Task<List<RaceLogPlayerWeek>> GetForPlayerAsync(string playerTag, int limit, CancellationToken ct = default);

    Task PruneAsync(DateTime beforeUtc, CancellationToken ct = default);
}

/// <summary>Живые карточки КВ (Telegram-виджеты): какие уже есть у кланов.</summary>
public interface IWarWidgetRepository
{
    Task<WarWidget?> GetAsync(int clanId, string lang, CancellationToken ct = default);

    /// <summary>Карточки, которые показывали после этого момента: их и обновляет воркер.</summary>
    Task<List<WarWidget>> ShownSinceAsync(DateTime sinceUtc, CancellationToken ct = default);

    Task AddAsync(WarWidget widget, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Оплата через банку Монобанка: заказы с кодом и переводы из выписки.</summary>
public interface IJarRepository
{
    /// <summary>Неоплаченный заказ человека на то же самое, не старше указанного момента, - отслеживаемый.</summary>
    Task<JarOrder?> GetOpenOrderAsync(long telegramUserId, string product, int days, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Заказ по коду - отслеживаемый. Код повторяется только у давно закрытых заказов: берётся свежий.</summary>
    Task<JarOrder?> GetByCodeAsync(string code, CancellationToken ct = default);

    Task<JarOrder?> GetOrderAsync(int id, CancellationToken ct = default);

    /// <summary>Код уже занят заказом не старше указанного момента.</summary>
    Task<bool> CodeTakenAsync(string code, DateTime sinceUtc, CancellationToken ct = default);

    Task AddOrderAsync(JarOrder order, CancellationToken ct = default);

    /// <summary>Заказы с указанного момента, свежие первыми - для панели.</summary>
    Task<List<JarOrder>> GetOrdersSinceAsync(DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Номера операций, которые уже записаны, - из переданных.</summary>
    Task<HashSet<string>> KnownTxAsync(IReadOnlyCollection<string> txIds, CancellationToken ct = default);

    Task AddIncomingAsync(JarIncoming incoming, CancellationToken ct = default);

    Task<JarIncoming?> GetIncomingAsync(int id, CancellationToken ct = default);

    /// <summary>Переводы без заказа с указанного момента, свежие первыми.</summary>
    Task<List<JarIncoming>> GetUnmatchedSinceAsync(DateTime sinceUtc, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IPlayerAlertPrefsRepository
{
    /// <summary>Настройки человека — отслеживаемые. null — он их ещё не трогал.</summary>
    Task<PlayerAlertPrefs?> GetAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>Настройки человека, заведённые при первом обращении. Отслеживаемые.</summary>
    Task<PlayerAlertPrefs> GetOrCreateAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>Кто явно включил «Стоп-тильт» — нужны, когда платный доступ выключен владельцем.</summary>
    Task<List<long>> OptedInAsync(CancellationToken ct = default);

    /// <summary>Кто включил «Стоп-тильт» без Плюса и ещё не израсходовал бесплатные сигналы.</summary>
    Task<List<long>> FreeSignalUsersAsync(CancellationToken ct = default);

    /// <summary>У кого уже было знакомство с тильт-типом — чтобы не писать второй раз.</summary>
    Task<HashSet<long>> IntroducedAsync(CancellationToken ct = default);

    /// <summary>У кого стоит пауза — после неё надо написать «можно».</summary>
    Task<List<long>> PausedUsersAsync(CancellationToken ct = default);

    /// <summary>Кого ведёт трекер боёв: включён и личка открыта, или ещё висит карточка захода.</summary>
    Task<List<long>> TrackerUsersAsync(CancellationToken ct = default);

    /// <summary>Для панели владельца: у скольких трекер включён сейчас и сколько его вообще включали.</summary>
    Task<(int Enabled, int Total)> TrackerCountsAsync(CancellationToken ct = default);

    /// <summary>
    /// Все настройки разом, без отслеживания - для ежедневных рассылок: часовой пояс,
    /// отказ и «личка закрыта» каждого одним запросом, а не запросом на человека.
    /// </summary>
    Task<List<PlayerAlertPrefs>> GetAllAsync(CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IClanMessageRepository
{
    /// <summary>
    /// Когда этот клан последний раз писал тому. null — ещё не писал.
    /// По этому времени и держится ограничение «раз в сутки на пару».
    /// </summary>
    Task<DateTime?> GetLastSentAtAsync(int fromClanId, int toClanId, CancellationToken ct = default);

    /// <summary>Сколько сообщений клан отправил с указанного момента — защита от веера по всем сразу.</summary>
    Task<int> CountSentSinceAsync(int fromClanId, DateTime sinceUtc, CancellationToken ct = default);

    Task AddAsync(ClanMessage message, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IChallengeRepository
{
    Task<List<ChallengeEntry>> GetEntriesAsync(string eventId, CancellationToken ct = default);
    Task<ChallengeEntry?> GetEntryAsync(string eventId, long telegramUserId, CancellationToken ct = default);
    Task AddAsync(ChallengeEntry entry, CancellationToken ct = default);

    /// <summary>Все события, в которых кто-то участвует, и сколько там участников.</summary>
    Task<List<(string EventId, int Count, DateTime LastJoinedUtc)>> GetEventCountsAsync(CancellationToken ct = default);

    /// <summary>
    /// Переносит участников одного события в другое. Кто есть в обоих - остаётся одна
    /// запись, с более ранним вступлением. Возвращает, сколько перенесено.
    /// </summary>
    Task<int> MergeAsync(string fromEventId, string toEventId, CancellationToken ct = default);
}

/// <summary>Лига дуэлей 1х1: профили с рейтингом и сами дуэли.</summary>
public interface IDuelRepository
{
    Task<DuelProfile?> GetProfileAsync(long telegramUserId, CancellationToken ct = default);
    Task<DuelProfile?> GetProfileByTagAsync(string playerTag, CancellationToken ct = default);
    Task<List<DuelProfile>> GetProfilesAsync(IReadOnlyCollection<long> telegramUserIds, CancellationToken ct = default);
    Task AddProfileAsync(DuelProfile profile, CancellationToken ct = default);

    /// <summary>Лучшие по рейтингу среди тех, кто сыграл хотя бы одну дуэль.</summary>
    Task<List<DuelProfile>> GetTopAsync(int limit, CancellationToken ct = default);
    Task<int> CountProfilesAsync(CancellationToken ct = default);

    /// <summary>Место по рейтингу: сколько сыгравших стоят выше, плюс один.</summary>
    Task<int> RankOfAsync(int rating, CancellationToken ct = default);

    /// <summary>false - эту карточку уже кто-то принял (уникальный индекс по сообщению).</summary>
    Task<bool> TryAddDuelAsync(Duel duel, CancellationToken ct = default);
    Task<Duel?> GetDuelAsync(int id, CancellationToken ct = default);
    Task<List<Duel>> GetActiveAsync(CancellationToken ct = default);
    Task<Duel?> GetActiveForUserAsync(long telegramUserId, CancellationToken ct = default);
    Task<List<Duel>> GetRecentForUserAsync(long telegramUserId, int limit, CancellationToken ct = default);
    Task<List<Duel>> GetRecentAsync(int limit, CancellationToken ct = default);

    /// <summary>Сколько рейтинговых дуэлей у этой пары с указанного момента - против фарма рейтинга.</summary>
    Task<int> CountRatedBetweenAsync(long a, long b, DateTime sinceUtc, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Челленджи блогеров.</summary>
public interface ICreatorChallengeRepository
{
    Task<CreatorChallenge?> GetByCodeAsync(string code, CancellationToken ct = default);
    Task<List<CreatorChallenge>> GetByCreatorAsync(long creatorTelegramUserId, CancellationToken ct = default);

    /// <summary>Для вкладки «Челлендж»: не закончились или закончились не раньше указанного момента.</summary>
    Task<List<CreatorChallenge>> GetVisibleAsync(DateTime endedAfterUtc, int limit, CancellationToken ct = default);

    /// <summary>Идут сейчас (с запасом после конца - добрать последние бои).</summary>
    Task<List<CreatorChallenge>> GetRunningAsync(DateTime nowUtc, TimeSpan grace, CancellationToken ct = default);

    Task AddAsync(CreatorChallenge challenge, CancellationToken ct = default);
    Task DeleteAsync(CreatorChallenge challenge, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IChannelPostRepository
{
    Task<ChannelPost?> GetAsync(int id, CancellationToken ct = default);

    /// <summary>Свежие первыми. states пустой - любые.</summary>
    Task<List<ChannelPost>> ListAsync(IReadOnlyCollection<ChannelPostState> states, int limit, CancellationToken ct = default);

    Task<bool> ExistsAsync(string sourceKey, CancellationToken ct = default);

    /// <summary>false - пост с таким SourceKey уже есть (уникальный индекс): второй черновик той же новости не нужен.</summary>
    Task<bool> TryAddAsync(ChannelPost post, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}


/// <summary>Новогодний календарь: кто какие окошки открыл.</summary>
public interface IAdventRepository
{
    /// <summary>Номера окошек, которые человек уже открыл.</summary>
    Task<List<int>> GetOpenedAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>Записать открытие. false - это окошко у него уже открыто.</summary>
    Task<bool> TryAddAsync(long telegramUserId, int day, DateTime openedUtc, CancellationToken ct = default);

    /// <summary>Сколько людей открыли окошко этого дня.</summary>
    Task<int> OpenersAsync(int day, CancellationToken ct = default);

    /// <summary>Сколько людей открыли хотя бы одно окошко.</summary>
    Task<int> PlayersAsync(CancellationToken ct = default);
}

/// <summary>Развлечения клана: колесо удачи и награды от главы.</summary>
public interface IClanFunRepository
{
    Task AddAsync(ClanFunEvent e, CancellationToken ct = default);

    /// <summary>События клана с момента since, новые первыми.</summary>
    Task<List<ClanFunEvent>> SinceAsync(int clanId, DateTime sinceUtc, CancellationToken ct = default);
}

/// <summary>Челленджи внутри клана.</summary>
public interface IClanChallengeRepository
{
    Task AddAsync(ClanChallenge c, CancellationToken ct = default);

    /// <summary>Последний челлендж клана (идущий или завершённый); отслеживается.</summary>
    Task<ClanChallenge?> GetLatestAsync(int clanId, CancellationToken ct = default);

    /// <summary>Все идущие челленджи - для тика воркера; отслеживаются.</summary>
    Task<List<ClanChallenge>> GetActiveAsync(CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Сохранённые аккаунты человека (основной и твинки).</summary>
public interface IPlayerAccountRepository
{
    Task<List<PlayerAccount>> GetAsync(long telegramUserId, CancellationToken ct = default);

    /// <summary>Добавить или обновить имя. false - такой уже был.</summary>
    Task<bool> UpsertAsync(long telegramUserId, string playerTag, string name, CancellationToken ct = default);

    Task<bool> RemoveAsync(long telegramUserId, string playerTag, CancellationToken ct = default);
}

/// <summary>Запланированные рассылки владельца.</summary>
public interface IScheduledBroadcastRepository
{
    Task AddAsync(ScheduledBroadcast b, CancellationToken ct = default);
    Task<ScheduledBroadcast?> GetAsync(int id, CancellationToken ct = default);

    /// <summary>Последние рассылки: ждущие и недавно отправленные.</summary>
    Task<List<ScheduledBroadcast>> RecentAsync(int take, CancellationToken ct = default);

    /// <summary>Созревшие к отправке; отслеживаются.</summary>
    Task<List<ScheduledBroadcast>> DueAsync(DateTime nowUtc, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}
