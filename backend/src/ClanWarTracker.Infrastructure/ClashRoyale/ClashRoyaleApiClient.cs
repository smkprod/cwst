using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace ClanWarTracker.Infrastructure.ClashRoyale;

/// <summary>
/// Клиент официального Clash Royale API (https://developer.clashroyale.com).
/// Тег в URL кодируется: # -> %23. Ответы кэшируются на 2 минуты,
/// чтобы не упереться в rate limit при 100+ кланах.
/// </summary>
public class ClashRoyaleApiClient(HttpClient http, IMemoryCache cache) : IClashRoyaleApi
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    /// <summary>Сколько держим «последнее хорошее» состояние войны на случай падения CR API.</summary>
    private static readonly TimeSpan StaleTtl = TimeSpan.FromMinutes(30);

    public async Task<WarStatus?> GetCurrentWarAsync(string clanTag, CancellationToken ct = default)
    {
        var staleKey = $"war-stale:{clanTag}";
        try
        {
            var fresh = await FetchCurrentWarAsync(clanTag, ct);
            // Держим копию отдельно от основного кэша: она переживает его истечение
            // и выручает, когда CR API уходит на обслуживание.
            cache.Set(staleKey, fresh, new MemoryCacheEntryOptions
            {
                Size = 50,
                AbsoluteExpirationRelativeToNow = StaleTtl,
            });
            return fresh;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // CR API прилёг. Лучше показать данные пятиминутной давности, чем пустой
            // экран с ошибкой: за это время в войне всё равно почти ничего не меняется.
            // Ошибку ключа (403) сюда не пускаем — её обязан увидеть владелец.
            if (cache.TryGetValue(staleKey, out WarStatus? stale)) return stale;
            throw;
        }
    }

    private async Task<WarStatus?> FetchCurrentWarAsync(string clanTag, CancellationToken ct)
    {
        return await cache.GetOrCreateAsync($"war:{clanTag}", async entry =>
        {
            entry.Size = 50; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;

            using var resp = await http.GetAsync($"clans/{Encode(clanTag)}/currentriverrace", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new InvalidOperationException(
                    "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com " +
                    "с IP сервера (Render: Settings → Outbound IPs) и обнови CLASH_ROYALE_API_TOKEN.");
            if ((int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests)
                throw new HttpRequestException(
                    $"Clash Royale API временно недоступен ({(int)resp.StatusCode}). Попробуйте через минуту.",
                    null, resp.StatusCode);
            resp.EnsureSuccessStatusCode();

            var race = await resp.Content.ReadFromJsonAsync<RiverRaceResponse>(cancellationToken: ct);
            if (race?.Clan is null) return null;

            // ВАЖНО: в CR API periodIndex сквозной за сезон (неделя*7 + день, напр. 17),
            // а вся наша логика ждёт день недели гонки 0..6 (0-2 тренировка, 3-6 война).
            var dayIndex = ((race.PeriodIndex % 7) + 7) % 7;

            var isWarDay = (race.PeriodType ?? "training") is "warDay" or "colosseum";
            // Первый военный день: военные колоды = сыгранные сегодня (точно).
            // Дальше WarDecksUsed уточняется по снапшоту первого дня в Application-слое.
            var isFirstWarDay = isWarDay && dayIndex == 3;

            var realSeasonId = await ResolveRealSeasonIdAsync(clanTag, race.SectionIndex, race.SeasonId, ct);

            return new WarStatus
            {
                ClanTag = race.Clan.Tag,
                PeriodType = race.PeriodType ?? "training",
                PeriodIndex = dayIndex,
                SeasonId = realSeasonId,
                SectionIndex = race.SectionIndex,
                // Точное время конца из API, если CR его отдал; иначе допущение «след. 10:00 UTC»
                DayEndsAtUtc = ApiDayEnd(race.WarEndTime, race.CollectionEndTime)
                               ?? ComputeDayEnd(race.PeriodIndex),
                Participants = (race.Clan.Participants ?? []).Select(p => new WarParticipant
                {
                    PlayerTag = p.Tag,
                    Name = p.Name,
                    DecksUsedToday = p.DecksUsedToday,
                    DecksUsed = p.DecksUsed,
                    WarDecksUsed = !isWarDay ? 0 : isFirstWarDay ? p.DecksUsedToday : p.DecksUsed,
                    Fame = p.Fame,
                    RepairPoints = p.RepairPoints,
                    BoatAttacks = p.BoatAttacks
                }).ToList(),
                RaceClans = (race.Clans ?? [])
                    .Where(c => c?.Tag is not null)
                    .Select(c => new RaceClanStanding
                    {
                        Tag = c!.Tag,
                        Name = c.Name,
                        // ВАЖНО (CR API): periodPoints = медали за СЕГОДНЯ, clan.fame = очки лодки.
                        TodayFame = c.PeriodPoints,     // медали за сегодняшний бой
                        BoatPoints = c.Fame,            // очки лодки (boat) за сегодня
                        // Fame (накопленная за неделю) = сумма по участникам
                        Fame = c.Participants?.Sum(p => p.Fame) ?? c.PeriodPoints,
                        ParticipantCount = c.Participants?.Count ?? 0,
                        DecksUsedToday = c.Participants?.Sum(p => p.DecksUsedToday) ?? 0,
                        DecksUsed = c.Participants?.Sum(p => p.DecksUsed) ?? 0,
                        IsFinished = !string.IsNullOrEmpty(c.FinishTime),
                        DayPoints = BuildCurrentWeekPoints(race, c.Tag),
                        Players = (c.Participants ?? [])
                            .Select(p => new RaceClanPlayer(p.Tag, p.Name, p.Fame, p.DecksUsed, p.DecksUsedToday))
                            .ToList(),
                    }).ToList(),
                // Официальный по-дневный лог для нашего клана (periodLogs[].items[] где clan.tag == наш).
                // ВАЖНО: periodIndex в логе сквозной за сезон и может включать ПРОШЛЫЕ недели.
                // Не выбрасываем их (масштаб индексов у CR плавает между неделями/сезонами) —
                // размечаем каждый день признаком WeekOffset (0 = текущая неделя, 1 = прошлая…),
                // а потребители сами решают, что показывать и как подписывать.
                DayLogs = BuildDayLogs(race),
            };
        });
    }

    private static List<WarPeriodLog> BuildDayLogs(RiverRaceResponse race) =>
        BuildDayLogsFor(race, race.Clan!.Tag);

    /// <summary>
    /// Очки по завершённым военным дням текущей недели для произвольного клана гонки.
    /// Первый день недели идёт первым. Пусто, если лога по этому клану нет.
    /// </summary>
    private static List<int> BuildCurrentWeekPoints(RiverRaceResponse race, string clanTag) =>
        BuildDayLogsFor(race, clanTag)
            .Where(d => d.WeekOffset == 0 && d.DayIndex >= 3)
            .OrderBy(d => d.DayIndex)
            .Select(d => d.PointsEarned)
            .ToList();

    private static List<WarPeriodLog> BuildDayLogsFor(RiverRaceResponse race, string clanTag)
    {
        var entries = (race.PeriodLogs ?? [])
            .Select(pl =>
            {
                var mine = pl.Items?.FirstOrDefault(i =>
                    string.Equals(i.Clan?.Tag, clanTag, StringComparison.OrdinalIgnoreCase));
                return mine is null ? null : new WarPeriodLog
                {
                    PeriodIndex = pl.PeriodIndex,
                    DayIndex = ((pl.PeriodIndex % 7) + 7) % 7,
                    PointsEarned = mine.PointsEarned,
                    ProgressEndOfDay = mine.ProgressEndOfDay,
                    EndOfDayRank = mine.EndOfDayRank,
                    NumOfDefensesRemaining = mine.NumOfDefensesRemaining,
                    ProgressEarnedFromDefenses = mine.ProgressEarnedFromDefenses,
                };
            })
            .Where(x => x is not null)
            .Select(x => x!)
            .OrderBy(x => x.PeriodIndex)
            .ToList();
        if (entries.Count == 0) return entries;

        // Якорь текущей недели: если race.periodIndex сквозной (>= 7) — берём его неделю.
        // Иначе (индекс со сброшенной базой) считаем текущей неделю самого свежего периода,
        // НО только если лог «дотягивается» до текущего дня недели — иначе это прошлая неделя
        // (например, 1-й военный день: завершённых периодов этой недели ещё нет).
        var maxWeek = entries.Max(e => e.PeriodIndex / 7);
        var currentDayIndex = ((race.PeriodIndex % 7) + 7) % 7;
        int currentWeek;
        if (race.PeriodIndex >= 7)
        {
            currentWeek = race.PeriodIndex / 7;
        }
        else
        {
            var maxWeekMaxDay = entries.Where(e => e.PeriodIndex / 7 == maxWeek).Max(e => e.DayIndex);
            // Периоды лога — ЗАВЕРШЁННЫЕ дни, т.е. максимум текущей недели = currentDayIndex-1.
            currentWeek = maxWeekMaxDay < currentDayIndex ? maxWeek : maxWeek + 1;
        }

        foreach (var e in entries)
            e.WeekOffset = Math.Max(0, currentWeek - e.PeriodIndex / 7);
        return entries;
    }

    /// <summary>
    /// Имя игрока по тегу. Кэшируем на полчаса: имя меняется редко, а за ним стоит
    /// /players/{tag} — самый тяжёлый ответ API (весь профиль со всей коллекцией).
    /// Без кэша серия /bind подряд означала серию полных загрузок профиля, и бот
    /// заметно подвисал.
    /// </summary>
    public async Task<string?> GetPlayerNameAsync(string playerTag, CancellationToken ct = default)
    {
        return await cache.GetOrCreateAsync($"playername:{playerTag}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30);

            using var resp = await http.GetAsync($"players/{Encode(playerTag)}", ct);

            // 403 — это про ключ, а не про игрока: пробрасываем, чтобы админ увидел
            // сообщение, и ничего не кэшируем (исключение из GetOrCreateAsync выходит наружу).
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new InvalidOperationException(
                    "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com " +
                    "с IP сервера (Render: Settings → Outbound IPs) и обнови CLASH_ROYALE_API_TOKEN.");

            if (!resp.IsSuccessStatusCode)
            {
                // «Не найден» держим минуту: опечатку в теге исправят и повторят сразу,
                // а получасовой кэш промаха выглядел бы как поломка.
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return (string?)null;
            }

            var player = await resp.Content.ReadFromJsonAsync<NamedEntity>(cancellationToken: ct);
            return player?.Name;
        });
    }

    public async Task<string?> GetClanNameAsync(string clanTag, CancellationToken ct = default)
    {
        using var resp = await http.GetAsync($"clans/{Encode(clanTag)}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new InvalidOperationException(
                "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com " +
                "с IP сервера (Render: Settings → Outbound IPs) и обнови CLASH_ROYALE_API_TOKEN.");
        if (!resp.IsSuccessStatusCode) return null;
        var clan = await resp.Content.ReadFromJsonAsync<NamedEntity>(cancellationToken: ct);
        return clan?.Name;
    }

    public async Task<string?> GetPlayerClanTagAsync(string playerTag, CancellationToken ct = default)
    {
        // Кэшируем: вызывается при каждом открытии Mini App (авто-определение клана)
        return await cache.GetOrCreateAsync($"playerclan:{playerTag}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            using var resp = await http.GetAsync($"players/{Encode(playerTag)}", ct);
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new InvalidOperationException(
                    "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com " +
                    "с IP сервера (Render: Settings → Outbound IPs) и обнови CLASH_ROYALE_API_TOKEN.");
            if (!resp.IsSuccessStatusCode) return null;
            var player = await resp.Content.ReadFromJsonAsync<PlayerWithClan>(cancellationToken: ct);
            return player?.Clan?.Tag;
        });
    }

    /// <summary>
    /// /currentriverrace всегда отдаёт seasonId=0 (баг CR API), хотя весь наш дедуп/история
    /// снимков завязаны на реальный сезон. Уточняем по официальному журналу (/riverracelog),
    /// правило - в <see cref="RealSeasonId"/>. Журнал недоступен — отдаём сырое значение как есть.
    /// </summary>
    private async Task<int> ResolveRealSeasonIdAsync(string clanTag, int currentSectionIndex, int rawSeasonId, CancellationToken ct)
    {
        try
        {
            return RealSeasonId(currentSectionIndex, rawSeasonId, await GetRiverRaceLogAsync(clanTag, ct));
        }
        catch { /* журнал не критичен — используем сырое значение */ }
        return rawSeasonId;
    }

    /// <summary>
    /// Сезон текущей недели по журналу (свежие недели первыми). Сравниваем номер недели в
    /// сезоне: последняя завершённая неделя с номером БОЛЬШЕ текущего может быть только
    /// из прошлого сезона (колизей) - значит, сезон сменился, +1. Меньше или равна - тот
    /// же сезон.
    ///
    /// «Равна» - это смена недели: журнал уже записал только что сыгранную неделю, а
    /// /currentriverrace ещё минуты отдаёт её же номер. Раньше правило было «неделя 0 -
    /// значит, сезон + 1», и в такой момент первая неделя сезона 137 записалась ещё и
    /// первой неделей несуществующего 138. Обратная гонка (текущая уже неделя 1, а журнал
    /// ещё не обновился и последним в нём колизей прошлого сезона) тоже даёт верный +1.
    /// </summary>
    internal static int RealSeasonId(int currentSectionIndex, int rawSeasonId, IReadOnlyList<RiverRaceLogWeek> log)
    {
        if (log.Count == 0) return rawSeasonId;
        var newest = log[0];
        return newest.SectionIndex > currentSectionIndex ? newest.SeasonId + 1 : newest.SeasonId;
    }

    private static string Encode(string tag) => Uri.EscapeDataString(tag); // "#" -> "%23"

    /// <summary>
    /// Точное время конца текущего дня из ответа API (warEndTime/collectionEndTime).
    /// CR заполняет эти поля не всегда; используем только если время в будущем и не дальше
    /// 26 часов (граница ДНЯ, а не конца недели). Иначе — null и работает допущение по умолчанию.
    /// </summary>
    private static DateTime? ApiDayEnd(string? warEndTime, string? collectionEndTime)
    {
        var end = ParseCrTime(warEndTime) ?? ParseCrTime(collectionEndTime);
        if (end is not { } e) return null;
        var now = DateTime.UtcNow;
        return e > now && e <= now.AddHours(26) ? e : null;
    }

    /// <summary>
    /// Фолбэк, когда API не отдал время конца дня.
    /// День River Race заканчивается каждый день в ~10:00 UTC (смена дня).
    /// MVP-аппроксимация: ближайшие 10:00 UTC в будущем.
    /// </summary>
    private static DateTime ComputeDayEnd(int periodIndex)
    {
        var now = DateTime.UtcNow;
        var todayEnd = new DateTime(now.Year, now.Month, now.Day, 10, 0, 0, DateTimeKind.Utc);
        return now < todayEnd ? todayEnd : todayEnd.AddDays(1);
    }

    // ---- JSON-модели ответа CR API (только нужные поля) ----
    private record RiverRaceResponse(
        [property: JsonPropertyName("periodType")] string? PeriodType,
        [property: JsonPropertyName("periodIndex")] int PeriodIndex,
        [property: JsonPropertyName("seasonId")] int SeasonId,
        [property: JsonPropertyName("sectionIndex")] int SectionIndex,
        [property: JsonPropertyName("clan")] RaceClan? Clan,
        [property: JsonPropertyName("clans")] List<RaceClan>? Clans,
        [property: JsonPropertyName("periodLogs")] List<PeriodLog>? PeriodLogs,
        [property: JsonPropertyName("warEndTime")] string? WarEndTime,
        [property: JsonPropertyName("collectionEndTime")] string? CollectionEndTime);

    private record PeriodLog(
        [property: JsonPropertyName("periodIndex")] int PeriodIndex,
        [property: JsonPropertyName("items")] List<PeriodLogEntry>? Items);

    private record PeriodLogEntry(
        [property: JsonPropertyName("clan")] PeriodLogClan? Clan,
        [property: JsonPropertyName("pointsEarned")] int PointsEarned,
        [property: JsonPropertyName("progressStartOfDay")] int ProgressStartOfDay,
        [property: JsonPropertyName("progressEndOfDay")] int ProgressEndOfDay,
        [property: JsonPropertyName("endOfDayRank")] int EndOfDayRank,
        [property: JsonPropertyName("numOfDefensesRemaining")] int NumOfDefensesRemaining,
        [property: JsonPropertyName("progressEarnedFromDefenses")] int ProgressEarnedFromDefenses);

    private record PeriodLogClan([property: JsonPropertyName("tag")] string? Tag);

    private record RaceClan(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("fame")] int Fame,
        [property: JsonPropertyName("periodPoints")] int PeriodPoints,
        [property: JsonPropertyName("finishTime")] string? FinishTime,
        [property: JsonPropertyName("participants")] List<RaceParticipant>? Participants);

    private record RaceParticipant(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("fame")] int Fame,
        [property: JsonPropertyName("repairPoints")] int RepairPoints,
        [property: JsonPropertyName("boatAttacks")] int BoatAttacks,
        [property: JsonPropertyName("decksUsed")] int DecksUsed,
        [property: JsonPropertyName("decksUsedToday")] int DecksUsedToday);

    public async Task<Dictionary<string, ClanMemberInfo>> GetClanMembersAsync(string clanTag, CancellationToken ct = default)
    {
        var members = await GetCachedMembersAsync(clanTag, ct);
        // GroupBy на случай дублей тегов в ответе API — ToDictionary иначе бросит исключение.
        return members?.Items?
                   .GroupBy(m => m.Tag, StringComparer.OrdinalIgnoreCase)
                   .ToDictionary(
                       g => g.Key,
                       g => new ClanMemberInfo(g.Key, g.First().Role, g.First().Trophies),
                       StringComparer.OrdinalIgnoreCase)
               ?? new Dictionary<string, ClanMemberInfo>(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<Dictionary<string, string>> GetClanMemberRolesAsync(string clanTag, CancellationToken ct = default)
    {
        var members = await GetClanMembersAsync(clanTag, ct);
        return members.ToDictionary(kv => kv.Key, kv => kv.Value.Role, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string?> GetPlayerClanRoleAsync(string clanTag, string playerTag, CancellationToken ct = default)
    {
        var roles = await GetClanMemberRolesAsync(clanTag, ct);
        return roles.TryGetValue(playerTag, out var role) ? role : null;
    }

    public async Task<int?> GetClanMemberCountAsync(string clanTag, CancellationToken ct = default)
    {
        var members = await GetCachedMembersAsync(clanTag, ct);
        return members?.Items?.Count;
    }

    /// <summary>Состав клана целиком — тот же кэшированный ответ, что и роли.</summary>
    public async Task<List<CrClanMember>> GetClanRosterAsync(string clanTag, CancellationToken ct = default)
    {
        var members = await GetCachedMembersAsync(clanTag, ct);
        return members?.Items?
            .Select(m => new CrClanMember(m.Tag, m.Name, m.Role, m.Trophies, m.Donations))
            .ToList() ?? [];
    }

    /// <summary>
    /// Профиль клана. Кэш 10 минут: состав и донат меняются в течение дня, но не поминутно,
    /// а карточку клана в поиске могут открывать подряд несколько человек.
    /// </summary>
    public async Task<CrClanInfo?> GetClanInfoAsync(string clanTag, CancellationToken ct = default)
    {
        return await cache.GetOrCreateAsync($"claninfo:{clanTag}", async entry =>
        {
            entry.Size = 20; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);

            using var resp = await http.GetAsync($"clans/{Encode(clanTag)}", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new InvalidOperationException(
                    "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com.");
            if (!resp.IsSuccessStatusCode)
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return null;
            }

            var c = await resp.Content.ReadFromJsonAsync<ClanProfileDetailed>(cancellationToken: ct);
            if (c is null) return null;

            return new CrClanInfo
            {
                Tag = c.Tag,
                Name = c.Name,
                Description = c.Description,
                Type = c.Type,
                ClanScore = c.ClanScore,
                ClanWarTrophies = c.ClanWarTrophies ?? 0,
                RequiredTrophies = c.RequiredTrophies,
                MemberCount = c.Members,
                DonationsPerWeek = c.DonationsPerWeek,
                LocationName = c.Location?.Name,
                LocationIsCountry = c.Location?.IsCountry ?? false,
            };
        });
    }

    private record ClanProfileDetailed(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("clanScore")] int ClanScore,
        [property: JsonPropertyName("clanWarTrophies")] int? ClanWarTrophies,
        [property: JsonPropertyName("requiredTrophies")] int RequiredTrophies,
        [property: JsonPropertyName("members")] int Members,
        [property: JsonPropertyName("donationsPerWeek")] int DonationsPerWeek,
        [property: JsonPropertyName("location")] LocationResponse? Location);

    /// <summary>
    /// Справочник карт меняется раз в сезон, а весит прилично — держим сутки.
    /// Ключ словаря — имя карты: именно по имени карты приходят и в профиле игрока,
    /// и в нашей базе мета-колод, а числовые id в разных источниках не совпадают.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, CrCatalogCard>> GetAllCardsAsync(CancellationToken ct = default)
    {
        var result = await cache.GetOrCreateAsync("cardcatalog", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24);

            using var resp = await http.GetAsync("cards", ct);
            if (!resp.IsSuccessStatusCode)
            {
                // Ошибку надолго не кэшируем, иначе сутки без колод из-за одной икоты
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
                return (Dictionary<string, CrCatalogCard>?)null;
            }

            var data = await resp.Content.ReadFromJsonAsync<CardCatalogResponse>(cancellationToken: ct);
            // items — обычные карты, supportItems — башенные войска. Войска в колоды не
            // входят, но нужны разбору боя: без них у «башни» в отчёте не было иконки.
            // Поиск в справочнике везде идёт по имени или id, так что лишние записи не мешают.
            var all = (data?.Items ?? []).Concat(data?.SupportItems ?? []).Where(c => CardIcon(c.IconUrls) != "");

            return all
                .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => new CrCatalogCard
                    {
                        Id = g.First().Id,
                        Name = g.First().Name,
                        ElixirCost = g.First().ElixirCost ?? 0,
                        Rarity = g.First().Rarity ?? "",
                        IconUrl = CardIcon(g.First().IconUrls),
                        EvoIconUrl = g.First().IconUrls?.EvolutionMedium,
                        HeroIconUrl = g.First().IconUrls?.HeroMedium,
                        MaxEvolutionLevel = g.First().MaxEvolutionLevel,
                    },
                    StringComparer.OrdinalIgnoreCase);
        });

        return result ?? new Dictionary<string, CrCatalogCard>(StringComparer.OrdinalIgnoreCase);
    }

    private record CardCatalogResponse(
        [property: JsonPropertyName("items")] List<CatalogCardResponse>? Items,
        [property: JsonPropertyName("supportItems")] List<CatalogCardResponse>? SupportItems = null);

    private record CatalogCardResponse(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("elixirCost")] int? ElixirCost,
        [property: JsonPropertyName("rarity")] string? Rarity,
        [property: JsonPropertyName("iconUrls")] CardIconUrls? IconUrls,
        [property: JsonPropertyName("id")] int Id = 0,
        [property: JsonPropertyName("maxEvolutionLevel")] int MaxEvolutionLevel = 0);

    public async Task<int?> GetClanWarTrophiesAsync(string clanTag, CancellationToken ct = default)
    {
        // Трофеи меняются только по итогам недели — кэш на час
        return await cache.GetOrCreateAsync($"wartrophies:{clanTag}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            using var resp = await http.GetAsync($"clans/{Encode(clanTag)}", ct);
            if (!resp.IsSuccessStatusCode) return (int?)null;
            var clan = await resp.Content.ReadFromJsonAsync<ClanProfile>(cancellationToken: ct);
            return clan?.ClanWarTrophies;
        });
    }

    public async Task<List<RiverRaceLogWeek>> GetRiverRaceLogAsync(string clanTag, CancellationToken ct = default)
    {
        // Журнал меняется только по итогам недели (понедельник ~10:00 UTC) — кэш 6 часов
        var result = await cache.GetOrCreateAsync($"racelog:{clanTag}", async entry =>
        {
            entry.Size = 300; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6);

            using var resp = await http.GetAsync($"clans/{Encode(clanTag)}/riverracelog?limit=10", ct);
            if (!resp.IsSuccessStatusCode)
            {
                // Ошибку не кэшируем надолго — попробуем снова через 5 минут
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                return new List<RiverRaceLogWeek>();
            }

            var log = await resp.Content.ReadFromJsonAsync<RiverRaceLogResponse>(cancellationToken: ct);
            var weeks = (log?.Items ?? [])
                .Select(w => new RiverRaceLogWeek
                {
                    SeasonId = w.SeasonId,
                    SectionIndex = w.SectionIndex,
                    Standings = (w.Standings ?? [])
                        .Where(s => s?.Clan?.Tag is not null)
                        .OrderBy(s => s!.Rank)
                        .Select(s => new RiverRaceLogStanding
                        {
                            Rank = s!.Rank,
                            TrophyChange = s.TrophyChange,
                            ClanTag = s.Clan!.Tag,
                            ClanName = s.Clan.Name,
                            // ВАЖНО (CR API, как и в /currentriverrace): clan.fame в журнале —
                            // это очки лодки (штурвалы), а МЕДАЛИ недели = сумма fame участников.
                            Fame = (s.Clan.Participants?.Sum(p => p.Fame) ?? 0) > 0
                                ? s.Clan.Participants!.Sum(p => p.Fame)
                                : s.Clan.Fame,
                            Participants = (s.Clan.Participants ?? [])
                                .Select(p => new RiverRaceLogPlayer
                                {
                                    PlayerTag = p.Tag,
                                    Name = p.Name,
                                    Fame = p.Fame,
                                    DecksUsed = p.DecksUsed,
                                }).ToList(),
                        }).ToList(),
                }).ToList();

            // Колизей = последняя неделя сезона. Число военных недель в сезоне разное (3 или 4),
            // поэтому определяем по контексту: неделя — колизей, если это максимальный section
            // своего сезона И в журнале уже есть неделя более позднего сезона (сезон завершён).
            // У текущего (самого свежего) сезона колизей ещё не отмечаем — он либо не наступил,
            // либо идёт прямо сейчас и в журнал ещё не попал.
            var maxNewerSeason = weeks.Count > 0 ? weeks.Max(w => w.SeasonId) : 0;
            foreach (var w in weeks)
            {
                var maxSectionInSeason = weeks.Where(x => x.SeasonId == w.SeasonId).Max(x => x.SectionIndex);
                w.IsColosseum = w.SeasonId < maxNewerSeason && w.SectionIndex == maxSectionInSeason;
            }
            return weeks;
        });
        return result ?? [];
    }

    private async Task<ClanMembersResponse?> GetCachedMembersAsync(string clanTag, CancellationToken ct)
    {
        return await cache.GetOrCreateAsync($"clanrole:{clanTag}", async entry =>
        {
            entry.Size = 20; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            using var resp = await http.GetAsync($"clans/{Encode(clanTag)}/members", ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<ClanMembersResponse>(cancellationToken: ct);
        });
    }

    // ---- JSON-модели журнала войн (/riverracelog) ----
    private record RiverRaceLogResponse(
        [property: JsonPropertyName("items")] List<LogItem>? Items);

    private record LogItem(
        [property: JsonPropertyName("seasonId")] int SeasonId,
        [property: JsonPropertyName("sectionIndex")] int SectionIndex,
        [property: JsonPropertyName("standings")] List<LogStanding>? Standings);

    private record LogStanding(
        [property: JsonPropertyName("rank")] int Rank,
        [property: JsonPropertyName("trophyChange")] int TrophyChange,
        [property: JsonPropertyName("clan")] LogClan? Clan);

    private record LogClan(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("fame")] int Fame,
        [property: JsonPropertyName("participants")] List<RaceParticipant>? Participants);

    public async Task<CrPlayerInfo?> GetPlayerInfoAsync(string playerTag, CancellationToken ct = default)
    {
        return await cache.GetOrCreateAsync($"playerinfo:{playerTag}", async entry =>
        {
            entry.Size = 50; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            return await LoadPlayerInfoAsync(playerTag, ct);
        });
    }

    public Task<CrPlayerInfo?> GetPlayerInfoUncachedAsync(string playerTag, CancellationToken ct = default) =>
        LoadPlayerInfoAsync(playerTag, ct);

    public Task<List<CrRecentBattle>> GetRecentBattlesUncachedAsync(string playerTag, CancellationToken ct = default) =>
        LoadBattlesAsync(playerTag, ct);

    private async Task<CrPlayerInfo?> LoadPlayerInfoAsync(string playerTag, CancellationToken ct)
    {
        using var resp = await http.GetAsync($"players/{Encode(playerTag)}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new InvalidOperationException(
                "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com.");
        if (!resp.IsSuccessStatusCode) return null;
        var data = await resp.Content.ReadFromJsonAsync<PlayerFullResponse>(cancellationToken: ct);
        if (data is null) return null;
        static CrPathOfLegend? MapPol(PathOfLegendResponse? p) =>
            p is null ? null : new CrPathOfLegend { Trophies = p.Trophies, LeagueNumber = p.LeagueNumber, Rank = p.Rank ?? 0 };

        // Потолок игровых уровней = наибольший maxLevel в коллекции (он у обычных карт).
        // Фолбэк на 15 нужен лишь если карт нет вовсе — тогда переводить всё равно нечего.
        var maxCardLevel = (data.Cards ?? []).Count > 0
            ? data.Cards!.Max(c => c.MaxLevel)
            : 15;

        return new CrPlayerInfo
        {
            Tag = data.Tag,
            Name = data.Name,
            ExpLevel = data.ExpLevel,
            Wins = data.Wins,
            Losses = data.Losses,
            Trophies = data.Trophies,
            BestTrophies = data.BestTrophies,
            ClanWarTrophies = data.ClanWarTrophies,
            ClanTag = data.Clan?.Tag,
            ClanName = data.Clan?.Name,
            ArenaName = data.Arena?.Name,
            WarDayWins = data.WarDayWins,
            BattleCount = data.BattleCount,
            ThreeCrownWins = data.ThreeCrownWins,
            CurrentWinLoseStreak = data.CurrentWinLoseStreak,
            CurrentPathOfLegend = MapPol(data.CurrentPathOfLegend),
            BestPathOfLegend = MapPol(data.BestPathOfLegend),
            LastPathOfLegend = MapPol(data.LastPathOfLegend),
            Role = data.Role,
            TotalDonations = data.TotalDonations,
            ChallengeMaxWins = data.ChallengeMaxWins,
            Badges = (data.Badges ?? [])
                .Where(b => b is not null && !string.IsNullOrEmpty(b.Name))
                .Select(b => new CrBadge
                {
                    Name = b!.Name, Level = b.Level ?? 0, MaxLevel = b.MaxLevel ?? 0,
                    Progress = b.Progress ?? 0, Target = b.Target ?? 0, IconUrl = b.IconUrls?.Large,
                })
                .ToList(),
            CurrentFavouriteCard = data.CurrentFavouriteCard?.Name,
            MaxCardLevel = maxCardLevel,
            CurrentDeck = (data.CurrentDeck ?? [])
                .Where(c => c is not null)
                .Select(c => new CrDeckCard
                {
                    Id = c!.Id,
                    Name = c.Name,
                    Level = ToGameLevel(c.Level, c.MaxLevel, maxCardLevel),
                    MaxLevel = maxCardLevel,
                    IconUrl = CardIcon(c.IconUrls),
                    EvolutionLevel = c.EvolutionLevel,
                    MaxEvolutionLevel = c.MaxEvolutionLevel,
                    EvoIconUrl = c.IconUrls?.EvolutionMedium,
                })
                .ToList(),
            Achievements = (data.Achievements ?? [])
                .Where(a => a is not null && !string.IsNullOrEmpty(a.Name))
                .Select(a => new CrAchievement { Name = a!.Name, Stars = a.Stars ?? 0, Value = a.Value ?? 0, Target = a.Target ?? 0, Info = a.Info })
                .ToList(),
            Cards = (data.Cards ?? [])
                .Where(c => c is not null)
                .Select(c => new CrCard
                {
                    Name = c!.Name,
                    Level = ToGameLevel(c.Level, c.MaxLevel, maxCardLevel),
                    MaxLevel = maxCardLevel,
                    IconUrl = CardIcon(c.IconUrls),
                    EvolutionLevel = c.EvolutionLevel,
                    MaxEvolutionLevel = c.MaxEvolutionLevel,
                    EvoIconUrl = c.IconUrls?.EvolutionMedium,
                })
                .OrderByDescending(c => c.Level)
                .ThenBy(c => c.Name)
                .ToList(),
        };
    }

    private record PlayerFullResponse(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("expLevel")] int ExpLevel,
        [property: JsonPropertyName("trophies")] int Trophies,
        [property: JsonPropertyName("bestTrophies")] int BestTrophies,
        [property: JsonPropertyName("clanWarTrophies")] int ClanWarTrophies,
        [property: JsonPropertyName("warDayWins")] int WarDayWins,
        [property: JsonPropertyName("battleCount")] int BattleCount,
        [property: JsonPropertyName("wins")] int Wins,
        [property: JsonPropertyName("losses")] int Losses,
        [property: JsonPropertyName("threeCrownWins")] int ThreeCrownWins,
        [property: JsonPropertyName("currentWinLoseStreak")] int CurrentWinLoseStreak,
        [property: JsonPropertyName("currentPathOfLegendSeasonResult")] PathOfLegendResponse? CurrentPathOfLegend,
        [property: JsonPropertyName("bestPathOfLegendSeasonResult")] PathOfLegendResponse? BestPathOfLegend,
        [property: JsonPropertyName("currentFavouriteCard")] CardResponse? CurrentFavouriteCard,
        [property: JsonPropertyName("currentDeck")] List<CardResponse>? CurrentDeck,
        [property: JsonPropertyName("arena")] ArenaRef? Arena,
        [property: JsonPropertyName("clan")] ClanRef? Clan,
        [property: JsonPropertyName("cards")] List<CardResponse>? Cards,
        [property: JsonPropertyName("lastPathOfLegendSeasonResult")] PathOfLegendResponse? LastPathOfLegend = null,
        [property: JsonPropertyName("role")] string? Role = null,
        [property: JsonPropertyName("totalDonations")] int TotalDonations = 0,
        [property: JsonPropertyName("challengeMaxWins")] int ChallengeMaxWins = 0,
        [property: JsonPropertyName("badges")] List<BadgeResponse>? Badges = null,
        [property: JsonPropertyName("achievements")] List<AchievementResponse>? Achievements = null);

    private record AchievementResponse(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("stars")] int? Stars,
        [property: JsonPropertyName("value")] int? Value,
        [property: JsonPropertyName("target")] int? Target,
        [property: JsonPropertyName("info")] string? Info);

    private record BadgeResponse(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("level")] int? Level,
        [property: JsonPropertyName("maxLevel")] int? MaxLevel,
        [property: JsonPropertyName("progress")] int? Progress,
        [property: JsonPropertyName("target")] int? Target,
        [property: JsonPropertyName("iconUrls")] BadgeIcons? IconUrls);

    private record BadgeIcons([property: JsonPropertyName("large")] string? Large);

    private record PathOfLegendResponse(
        [property: JsonPropertyName("trophies")] int Trophies,
        [property: JsonPropertyName("leagueNumber")] int LeagueNumber,
        [property: JsonPropertyName("rank")] int? Rank);

    private record ArenaRef([property: JsonPropertyName("name")] string Name);

    private record CardResponse(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("level")] int Level,
        [property: JsonPropertyName("maxLevel")] int MaxLevel,
        [property: JsonPropertyName("iconUrls")] CardIconUrls? IconUrls,
        // id карты — по нему считается популярность в снимках топа: он стабилен,
        // а имя зависит от языка ответа и может поменяться правкой локализации
        [property: JsonPropertyName("id")] int Id = 0,
        // Эволюции: maxEvolutionLevel > 0 — у карты вообще есть эволюция,
        // evolutionLevel > 0 — игрок её разблокировал. У старых карт полей нет.
        [property: JsonPropertyName("evolutionLevel")] int EvolutionLevel = 0,
        [property: JsonPropertyName("maxEvolutionLevel")] int MaxEvolutionLevel = 0,
        [property: JsonPropertyName("elixirCost")] int? ElixirCost = null,
        [property: JsonPropertyName("rarity")] string? Rarity = null);

    /// <summary>
    /// CR API отдаёт уровень карты в шкале её редкости: у легендарки потолок это 8,
    /// у обычной — 16, хотя в игре обе показываются как 16. Переводим в игровую шкалу
    /// сдвигом на разницу потолков. Потолок берём как максимум по коллекции игрока
    /// (он равен потолку обычных карт), а не хардкодим — Supercell поднимает его каждый год.
    /// </summary>
    private static int ToGameLevel(int level, int maxLevel, int maxCardLevel) =>
        maxLevel <= 0 ? level : level + (maxCardLevel - maxLevel);

    private record CardIconUrls(
        [property: JsonPropertyName("medium")] string? Medium,
        [property: JsonPropertyName("evolutionMedium")] string? EvolutionMedium = null,
        [property: JsonPropertyName("heroMedium")] string? HeroMedium = null);

    /// <summary>
    /// Иконка карты. У части новых карт обычной иконки в ответе нет, только
    /// геройская или эволюционная. Раньше такие карты просто выкидывались, и в
    /// колоде оставалось семь карт: в витрине дыра, а в мету колода не попадала вовсе.
    /// </summary>
    private static string CardIcon(CardIconUrls? icons) =>
        icons?.Medium ?? icons?.HeroMedium ?? icons?.EvolutionMedium ?? "";

    public async Task<CrTournament?> GetTournamentAsync(string tournamentTag, CancellationToken ct = default)
    {
        // Таблица турнира меняется во время игры — кэш короткий (2 минуты).
        return await cache.GetOrCreateAsync($"tournament:{tournamentTag}", async entry =>
        {
            entry.Size = 20; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            using var resp = await http.GetAsync($"tournaments/{Encode(tournamentTag)}", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new InvalidOperationException(
                    "CR API отклонил ключ (403). Ключ привязан к IP — создай новый на developer.clashroyale.com.");
            if (!resp.IsSuccessStatusCode) return null;
            var t = await resp.Content.ReadFromJsonAsync<TournamentResponse>(cancellationToken: ct);
            if (t is null) return null;
            return new CrTournament
            {
                Tag = t.Tag,
                Name = t.Name,
                Description = t.Description,
                Status = t.Status ?? "UNKNOWN",
                Capacity = t.Capacity,
                MaxCapacity = t.MaxCapacity,
                LevelCap = t.LevelCap,
                FirstPlaceCardPrize = t.FirstPlaceCardPrize,
                GameMode = t.GameMode?.Name,
                CreatedTime = ParseCrTime(t.CreatedTime),
                StartedTime = ParseCrTime(t.StartedTime),
                EndedTime = ParseCrTime(t.EndedTime),
                PreparationDuration = t.PreparationDuration,
                Duration = t.Duration,
                Members = (t.MembersList ?? [])
                    .Select(m => new CrTournamentMember
                    {
                        Tag = m.Tag,
                        Name = m.Name,
                        Rank = m.Rank,
                        PreviousRank = m.PreviousRank,
                        Score = m.Score,
                        ClanName = m.Clan?.Name,
                    })
                    .OrderBy(m => m.Rank == 0 ? int.MaxValue : m.Rank) // rank 0 = ещё без места, вниз
                    .ToList(),
            };
        });
    }

    /// <summary>CR API отдаёт время как "20260630T120000.000Z". null — пусто/не распарсилось.</summary>
    private static DateTime? ParseCrTime(string? s) =>
        DateTime.TryParseExact(s, "yyyyMMdd'T'HHmmss.fff'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? dt
            : null;

    private record TournamentResponse(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("capacity")] int Capacity,
        [property: JsonPropertyName("maxCapacity")] int MaxCapacity,
        [property: JsonPropertyName("levelCap")] int LevelCap,
        [property: JsonPropertyName("firstPlaceCardPrize")] int FirstPlaceCardPrize,
        [property: JsonPropertyName("preparationDuration")] int PreparationDuration,
        [property: JsonPropertyName("duration")] int Duration,
        [property: JsonPropertyName("createdTime")] string? CreatedTime,
        [property: JsonPropertyName("startedTime")] string? StartedTime,
        [property: JsonPropertyName("endedTime")] string? EndedTime,
        [property: JsonPropertyName("gameMode")] GameModeRef? GameMode,
        [property: JsonPropertyName("membersList")] List<TournamentMemberResponse>? MembersList);

    private record GameModeRef([property: JsonPropertyName("name")] string? Name);

    private record TournamentMemberResponse(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("rank")] int Rank,
        [property: JsonPropertyName("previousRank")] int PreviousRank,
        [property: JsonPropertyName("score")] int Score,
        [property: JsonPropertyName("clan")] ClanRef? Clan);

    public async Task<ClanWarRanking?> GetClanWarRankingAsync(string clanTag, CancellationToken ct = default)
    {
        // Итоговый объект кэшируем на час; сами списки рейтингов (тяжёлые) — на 6 часов ниже.
        return await cache.GetOrCreateAsync($"clanrank:{clanTag}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);

            using var resp = await http.GetAsync($"clans/{Encode(clanTag)}", ct);
            if (!resp.IsSuccessStatusCode) return null;
            var profile = await resp.Content.ReadFromJsonAsync<ClanProfileFull>(cancellationToken: ct);
            if (profile is null) return null;

            var result = new ClanWarRanking
            {
                ClanWarTrophies = profile.ClanWarTrophies ?? 0,
                CountryName = profile.Location is { IsCountry: true } l ? l.Name : null,
            };

            // Рейтинг страны (только если у клана указана страна — для регионов rankings нет)
            if (profile.Location is { IsCountry: true } loc)
            {
                var country = await GetWarRankingsAsync(loc.Id.ToString(), ct);
                if (country is not null)
                {
                    var mine = country.FirstOrDefault(x =>
                        string.Equals(x.Tag, clanTag, StringComparison.OrdinalIgnoreCase));
                    result.CountryRank = mine?.Rank;
                    result.CountryPreviousRank = mine?.PreviousRank;
                    result.CountryTop = country.Take(10).Select(x => new RankedClan
                    {
                        Tag = x.Tag,
                        Name = x.Name,
                        Rank = x.Rank,
                        PreviousRank = x.PreviousRank,
                        WarTrophies = x.ClanScore, // в rankings/clanwars clanScore = КВ-трофеи
                        Members = x.Members,
                    }).ToList();
                }
            }

            // Мировой рейтинг
            var global = await GetWarRankingsAsync("global", ct);
            var mineGlobal = global?.FirstOrDefault(x =>
                string.Equals(x.Tag, clanTag, StringComparison.OrdinalIgnoreCase));
            result.GlobalRank = mineGlobal?.Rank;
            result.GlobalPreviousRank = mineGlobal?.PreviousRank;

            return result;
        });
    }

    /// <summary>
    /// Колоды мирового топа. Один запрос за рейтингом и по одному за профилем каждого
    /// игрока, поэтому кэш на 12 часов: колоды лучших меняются не ежечасно, а платить
    /// два десятка запросов за каждый показ карточки нельзя.
    ///
    /// Профили тянем последовательно и молча пропускаем неудачные: половина списка
    /// полезнее, чем пустота из-за одного игрока, у которого профиль закрыт.
    /// </summary>
    public async Task<List<CrTopDeck>> GetTopPlayerDecksAsync(int limit = 20, CancellationToken ct = default)
    {
        var capped = Math.Clamp(limit, 1, 50);
        var result = await cache.GetOrCreateAsync($"topdecks:{capped}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12);

            // Из того же рейтинга, что и мировой топ: старый по кубкам приходит пустым,
            // и подбор колод «как у топа» молча не находил ни одной колоды.
            var (top, _) = await FetchLeaderboardAsync(capped, ct);
            if (top.Count == 0)
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
                return new List<CrTopDeck>();
            }

            var decks = new List<CrTopDeck>();
            foreach (var p in top)
            {
                if (ct.IsCancellationRequested) break;
                CrPlayerInfo? info;
                try { info = await GetPlayerInfoAsync(p.Tag, ct); }
                catch { continue; }   // закрытый или пропавший профиль — просто пропускаем
                if (info is null || info.CurrentDeck.Count == 0) continue;

                decks.Add(new CrTopDeck
                {
                    PlayerName = p.Name,
                    PlayerTag = p.Tag,
                    Rank = p.Rank,
                    Trophies = p.Trophies,
                    ClanName = p.ClanName,
                    Cards = info.CurrentDeck,
                });
            }
            return decks;
        });

        return result ?? [];
    }

    /// <summary>
    /// Мировой рейтинг по кубкам. 1000 — предел самого API, больше оно не отдаёт
    /// ни при каком limit, поэтому и просить больше незачем.
    /// Кэш короткий: снимок снимается раз в сутки, но ручку могут дёрнуть и вручную.
    /// </summary>
    public async Task<CrGlobalRanking> GetGlobalRankingAsync(int limit = 1000, CancellationToken ct = default)
    {
        var capped = Math.Clamp(limit, 1, 1000);
        var result = await cache.GetOrCreateAsync($"globalranking:{capped}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30);

            // Основной источник - новые глобальные рейтинги (/leaderboards). Старый
            // рейтинг по кубкам отвечает 200 с пустым списком: после перехода игры на
            // Path of Legends Supercell перестал его заполнять, и снимок не собирался
            // ни разу, хотя с виду запрос проходил успешно.
            // Первым - рейтинг Пути легенд: топ соревнуется именно там, и его
            // рейтинг (3000+) - то, что игроки называют «трофеями» топа. Новый
            // /leaderboards отдавал какой-то другой рейтинг с очками вроде «41».
            var (polPlayers, polReport) = await FetchPathOfLegendAsync(capped, ct);
            if (polPlayers.Count > 0) return CrGlobalRanking.Ok(polPlayers, polReport);

            var (players, report) = await FetchLeaderboardAsync(capped, ct);
            report = $"{polReport} | {report}";
            if (players.Count > 0) return CrGlobalRanking.Ok(players, report);

            // Запасной путь - прежний рейтинг: вдруг его вернут, а новый сломается.
            var legacyPath = $"locations/global/rankings/players?limit={capped}";
            using var resp = await http.GetAsync(legacyPath, ct);
            if (resp.IsSuccessStatusCode)
            {
                var data = await resp.Content.ReadFromJsonAsync<PlayerRankingsResponse>(cancellationToken: ct);
                var legacy = (data?.Items ?? [])
                    .Select(p => new CrRankedPlayer
                    {
                        Rank = p.Rank,
                        Tag = p.Tag,
                        Name = p.Name,
                        Trophies = p.Trophies,
                        ClanName = p.Clan?.Name,
                    })
                    .ToList();
                if (legacy.Count > 0) return CrGlobalRanking.Ok(legacy, $"{report} | {legacyPath}");
            }

            // Причина пишется целиком, с куском сырого ответа нового рейтинга: его
            // формат отсюда не проверить, и по этой строке в панели видно, что поправить.
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            return CrGlobalRanking.Failed($"{report} | запасной {legacyPath} → HTTP {(int)resp.StatusCode}, пусто");
        });
        return result ?? CrGlobalRanking.Failed("рейтинг не пришёл и причина неизвестна");
    }

    /// <summary>
    /// Игроки нового глобального рейтинга: сперва список рейтингов, потом нужный из них.
    ///
    /// Разбор нарочно гибкий. Формат ответа /leaderboards отсюда не проверить -
    /// доступа к API у разработки нет, - поэтому поля ищутся по нескольким именам,
    /// а при неудаче в отчёт кладётся кусок сырого ответа. Одна такая строка в
    /// панели владельца сразу показывает, как на самом деле называются поля.
    /// </summary>
    /// <returns>Игроки и строка-отчёт: откуда взяли или почему не вышло.</returns>
    private async Task<(List<CrRankedPlayer> Players, string Report)> FetchLeaderboardAsync(int limit, CancellationToken ct)
    {
        using var listResp = await http.GetAsync("leaderboards", ct);
        var listBody = await ReadBodyAsync(listResp, ct);
        if (!listResp.IsSuccessStatusCode)
            return (new List<CrRankedPlayer>(), $"GET leaderboards → HTTP {(int)listResp.StatusCode} {Cut(listBody)}");

        var boards = new List<(string Id, string Name)>();
        try
        {
            using var doc = JsonDocument.Parse(listBody);
            foreach (var e in Items(doc.RootElement))
            {
                var id = ReadString(e, "id");
                if (!string.IsNullOrEmpty(id)) boards.Add((id, ReadString(e, "name") ?? ""));
            }
        }
        catch (JsonException) { /* разбор ниже скажет, что список пуст */ }
        if (boards.Count == 0)
            return (new List<CrRankedPlayer>(), $"GET leaderboards → 200, рейтингов не разобрано: {Cut(listBody)}");

        // Главный рейтинг - Path of Legends: там соревнуется топ. Узнаём его по
        // названию, а если названия не подошли - берём первый и пишем, какой.
        var board = boards.FirstOrDefault(b =>
            b.Name.Contains("legend", StringComparison.OrdinalIgnoreCase)
            || b.Name.Contains("ranked", StringComparison.OrdinalIgnoreCase)
            || b.Name.Contains("path", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(board.Id)) board = boards[0];

        var players = new List<CrRankedPlayer>();
        string? after = null;
        for (var page = 0; page < 20 && players.Count < limit; page++)
        {
            var url = $"leaderboard/{Uri.EscapeDataString(board.Id)}?limit={limit - players.Count}"
                    + (after is null ? "" : $"&after={Uri.EscapeDataString(after)}");
            using var resp = await http.GetAsync(url, ct);
            var body = await ReadBodyAsync(resp, ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (players.Count > 0) break;   // половина рейтинга лучше, чем ничего
                return (new List<CrRankedPlayer>(), $"GET {url} → HTTP {(int)resp.StatusCode} {Cut(body)}");
            }

            var before = players.Count;
            after = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var e in Items(doc.RootElement))
                    if (RankedPlayer(e, players.Count + 1) is { } p) players.Add(p);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("paging", out var paging)
                    && paging.ValueKind == JsonValueKind.Object
                    && paging.TryGetProperty("cursors", out var cursors)
                    && cursors.ValueKind == JsonValueKind.Object)
                    after = ReadString(cursors, "after");
            }
            catch (JsonException) { /* ниже: ничего не разобрали */ }

            if (players.Count == before)
            {
                if (players.Count == 0)
                    return (new List<CrRankedPlayer>(), $"GET {url} (рейтинг «{board.Name}») → 200, игроков не разобрано: {Cut(body)}");
                break;
            }
            if (string.IsNullOrEmpty(after)) break;
        }

        var others = string.Join(", ", boards.Where(b => b.Id != board.Id).Select(b => $"{b.Id} «{b.Name}»"));
        return (players, $"рейтинг {board.Id} «{board.Name}»: {players.Count} игроков"
                         + (others.Length > 0 ? $"; ещё есть: {others}" : ""));
    }

    /// <summary>Глобальный рейтинг Пути легенд текущего сезона.</summary>
    private async Task<(List<CrRankedPlayer> Players, string Report)> FetchPathOfLegendAsync(int limit, CancellationToken ct)
    {
        var path = $"locations/global/pathoflegend/players?limit={limit}";
        using var resp = await http.GetAsync(path, ct);
        var body = await ReadBodyAsync(resp, ct);
        if (!resp.IsSuccessStatusCode)
            return (new List<CrRankedPlayer>(), $"GET {path} → HTTP {(int)resp.StatusCode}");

        var players = new List<CrRankedPlayer>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            foreach (var e in Items(doc.RootElement))
                if (RankedPlayer(e, players.Count + 1) is { } p) players.Add(p);
        }
        catch (JsonException) { /* ниже: пусто */ }

        return players.Count > 0
            ? (players, $"Путь легенд: {players.Count} игроков")
            : (players, $"GET {path} → 200, пусто");
    }

    /// <summary>Игрок из строки любого из рейтингов: поля у них называются по-разному.</summary>
    private static CrRankedPlayer? RankedPlayer(JsonElement e, int fallbackRank)
    {
        var tag = ReadString(e, "tag");
        if (string.IsNullOrEmpty(tag)) return null;
        return new CrRankedPlayer
        {
            Tag = tag,
            Name = ReadString(e, "name") ?? tag,
            Rank = ReadInt(e, "rank") ?? fallbackRank,
            // «score» нового лидерборда оказался не рейтингом (41 у первого места),
            // поэтому он последний; рейтинг Пути легенд называется eloRating.
            Trophies = ReadInt(e, "eloRating") ?? ReadInt(e, "rating")
                       ?? ReadInt(e, "trophies") ?? ReadInt(e, "score") ?? ReadInt(e, "points") ?? 0,
            ClanName = e.TryGetProperty("clan", out var clan) && clan.ValueKind == JsonValueKind.Object
                ? ReadString(clan, "name")
                : ReadString(e, "clanName"),
        };
    }

    private static IEnumerable<JsonElement> Items(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root.EnumerateArray().ToList();
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("items", out var items)
            && items.ValueKind == JsonValueKind.Array)
            return items.EnumerateArray().ToList();
        return [];
    }

    private static string? ReadString(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),   // id рейтинга может прийти числом
            _ => null,
        };
    }

    private static int? ReadInt(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var j)) return j;
        return null;
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try { return (await resp.Content.ReadAsStringAsync(ct)).Trim(); }
        catch { return ""; }
    }

    private static string Cut(string text) => text.Length <= 300 ? text : text[..300] + "…";

    /// <summary>
    /// Кусочек тела ответа для лога. Целиком не берём: у CR API это пара строк JSON,
    /// но полагаться на это в логе, который никто не ротирует, не стоит.
    /// </summary>
    private static async Task<string> SafeBodyAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            text = text.Trim();
            return text.Length <= 300 ? text : text[..300] + "…";
        }
        catch
        {
            return "";
        }
    }

    private record PlayerRankingsResponse(
        [property: JsonPropertyName("items")] List<PlayerRankingItem>? Items);

    private record PlayerRankingItem(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("rank")] int Rank,
        [property: JsonPropertyName("trophies")] int Trophies = 0,
        [property: JsonPropertyName("clan")] ClanRef? Clan = null);

    /// <summary>Топ-1000 кланов по КВ-трофеям для страны (id) или "global". Кэш 6 часов.</summary>
    private async Task<List<RankingItem>?> GetWarRankingsAsync(string locationId, CancellationToken ct)
    {
        return await cache.GetOrCreateAsync($"warrankings:{locationId}", async entry =>
        {
            entry.Size = 100; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6);
            using var resp = await http.GetAsync($"locations/{locationId}/rankings/clanwars?limit=1000", ct);
            if (!resp.IsSuccessStatusCode)
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10); // ошибку не кэшируем надолго
                return null;
            }
            var data = await resp.Content.ReadFromJsonAsync<RankingsResponse>(cancellationToken: ct);
            return data?.Items;
        });
    }

    public async Task<List<RankedClan>> GetCountryWarTopAsync(string countryName, int limit, CancellationToken ct = default)
    {
        var id = await cache.GetOrCreateAsync($"location:{countryName.ToLowerInvariant()}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1);
            using var resp = await http.GetAsync("locations?limit=300", ct);
            if (!resp.IsSuccessStatusCode)
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                return (long?)null;
            }
            var data = await resp.Content.ReadFromJsonAsync<LocationsResponse>(cancellationToken: ct);
            return data?.Items?.FirstOrDefault(l => l.IsCountry
                && string.Equals(l.Name, countryName, StringComparison.OrdinalIgnoreCase))?.Id;
        });
        if (id is null) return [];
        var items = await GetWarRankingsAsync(id.Value.ToString(), ct) ?? [];
        return items.Take(Math.Clamp(limit, 1, 1000)).Select(x => new RankedClan
        {
            Tag = x.Tag,
            Name = x.Name,
            Rank = x.Rank,
            PreviousRank = x.PreviousRank,
            WarTrophies = x.ClanScore,
            Members = x.Members,
        }).ToList();
    }

    private record LocationsResponse([property: JsonPropertyName("items")] List<LocationResponse>? Items);

    private record RankingsResponse([property: JsonPropertyName("items")] List<RankingItem>? Items);

    private record RankingItem(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("rank")] int Rank,
        [property: JsonPropertyName("previousRank")] int PreviousRank,
        [property: JsonPropertyName("clanScore")] int ClanScore,
        [property: JsonPropertyName("members")] int Members);

    private record ClanProfileFull(
        [property: JsonPropertyName("clanWarTrophies")] int? ClanWarTrophies,
        [property: JsonPropertyName("location")] LocationResponse? Location);

    private record LocationResponse(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("isCountry")] bool IsCountry);

    public async Task<List<CrBattle>> GetPlayerBattlelogAsync(string playerTag, CancellationToken ct = default)
    {
        var list = await cache.GetOrCreateAsync($"battlelog:{playerTag}", async entry =>
        {
            entry.Size = 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            using var resp = await http.GetAsync($"players/{Encode(playerTag)}/battlelog", ct);
            if (!resp.IsSuccessStatusCode) return new List<CrBattle>();
            var raw = await resp.Content.ReadFromJsonAsync<List<BattlelogEntry>>(cancellationToken: ct);
            if (raw is null) return new List<CrBattle>();

            var result = new List<CrBattle>();
            foreach (var b in raw)
            {
                var type = b.Type ?? "";
                // Военные бои: riverRacePvP / riverRaceDuel(Colosseum) / boatBattle
                var isWar = type.Contains("riverRace", StringComparison.OrdinalIgnoreCase)
                            || type.Contains("boatBattle", StringComparison.OrdinalIgnoreCase);
                if (!isWar) continue;

                var me = b.Team?.FirstOrDefault();
                if (me is null) continue;
                var time = ParseCrTime(b.BattleTime);
                if (time is null) continue;

                var opp = b.Opponent?.FirstOrDefault();
                var crownsFor = me.Crowns;
                var crownsAgainst = opp?.Crowns ?? 0;
                var isBoat = type.Contains("boat", StringComparison.OrdinalIgnoreCase);
                var won = isBoat ? (b.BoatBattleWon ?? crownsFor > crownsAgainst) : crownsFor > crownsAgainst;

                result.Add(new CrBattle
                {
                    BattleTimeUtc = time.Value,
                    PlayerTag = me.Tag,
                    PlayerName = me.Name,
                    Won = won,
                    CrownsFor = crownsFor,
                    CrownsAgainst = crownsAgainst,
                    OpponentName = opp?.Name,
                    Type = type,
                });
            }
            return result;
        });
        return list ?? [];
    }

    /// <summary>
    /// Последние бои игрока с колодами обеих сторон, без фильтра по режиму.
    /// Кэш пять минут: журнал обновляется после каждого боя, но дёргать его
    /// на каждый показ карточки незачем.
    /// </summary>
    public async Task<List<CrRecentBattle>> GetRecentBattlesAsync(string playerTag, CancellationToken ct = default) =>
        await FetchBattlesAsync(playerTag, "recentbattles", TimeSpan.FromMinutes(5), ct);

    /// <summary>
    /// Журнал для автозачёта: свой ключ кэша и всего двадцать секунд жизни.
    ///
    /// Двадцать, а не ноль: несколько матчей одной команды в разных турнирах попали бы
    /// на один и тот же профиль, и без кэша это были бы отдельные запросы к API.
    /// Двадцати секунд хватает, чтобы их склеить, и мало, чтобы задержать результат.
    /// </summary>
    public async Task<List<CrRecentBattle>> GetBattlesForAutoResultAsync(string playerTag, CancellationToken ct = default) =>
        await FetchBattlesAsync(playerTag, "autobattles", TimeSpan.FromSeconds(20), ct);

    private async Task<List<CrRecentBattle>> FetchBattlesAsync(
        string playerTag, string cachePrefix, TimeSpan ttl, CancellationToken ct)
    {
        var list = await cache.GetOrCreateAsync($"{cachePrefix}:{playerTag}", async entry =>
        {
            entry.Size = 150; // ~КБ: кэш ограничен суммой размеров
            entry.AbsoluteExpirationRelativeToNow = ttl;
            return await LoadBattlesAsync(playerTag, ct);
        });
        return list ?? [];
    }

    /// <summary>Журнал боёв прямо из API, без кэша: кэш - у обёрток выше.</summary>
    private async Task<List<CrRecentBattle>> LoadBattlesAsync(string playerTag, CancellationToken ct)
    {
        using var resp = await http.GetAsync($"players/{Encode(playerTag)}/battlelog", ct);
        if (!resp.IsSuccessStatusCode) return new List<CrRecentBattle>();

        var raw = await resp.Content.ReadFromJsonAsync<List<BattlelogEntry>>(cancellationToken: ct);
        var result = new List<CrRecentBattle>();

        foreach (var b in raw ?? [])
        {
            var me = b.Team?.FirstOrDefault();
            var opp = b.Opponent?.FirstOrDefault();
            var time = ParseCrTime(b.BattleTime);
            if (me is null || time is null) continue;

            var crownsFor = me.Crowns;
            var crownsAgainst = opp?.Crowns ?? 0;
            var isBoat = (b.Type ?? "").Contains("boat", StringComparison.OrdinalIgnoreCase);

            // Потолок игровой шкалы для этого боя - как в профиле: наибольший maxLevel
            // (он у обычных карт). Уровни в журнале - относительно редкости.
            var levelCap = (me.Cards ?? []).Concat(opp?.Cards ?? [])
                .Where(c => c is not null).Select(c => c!.MaxLevel).DefaultIfEmpty(0).Max();

            result.Add(new CrRecentBattle
            {
                BattleTimeUtc = time.Value,
                Type = b.Type ?? "",
                Won = isBoat ? (b.BoatBattleWon ?? crownsFor > crownsAgainst) : crownsFor > crownsAgainst,
                CrownsFor = crownsFor,
                CrownsAgainst = crownsAgainst,
                OpponentName = opp?.Name,
                OpponentTag = opp?.Tag,
                TeamTags = (b.Team ?? []).Select(x => x.Tag).Where(x => x is not null).ToList(),
                OpponentTags = (b.Opponent ?? []).Select(x => x.Tag).Where(x => x is not null).ToList(),
                MyDeck = Deck(me.Cards, levelCap),
                OpponentDeck = Deck(opp?.Cards, levelCap),
                ElixirLeaked = me.ElixirLeaked,
                TrophyChange = me.TrophyChange,
                GameModeId = b.GameMode?.Id,
                GameModeName = b.GameMode?.Name,
                LeagueNumber = b.LeagueNumber,
                DeckSelection = b.DeckSelection,
                ArenaName = b.Arena?.Name,
                Me = Side(me, levelCap),
                Opp = opp is null ? null : Side(opp, levelCap),
            });
        }
        return result;
    }

    /// <summary>
    /// Колода из боя. Level оставляем как пришёл (в шкале редкости), а GameLevel -
    /// в игровой шкале: потолок боя минус отставание карты от своего потолка.
    /// </summary>
    private static List<CrDeckCard> Deck(List<CardResponse>? cards, int levelCap = 0) =>
        (cards ?? [])
            .Where(c => c is not null)
            .Select(c => BattleCard(c!, levelCap))
            .ToList();

    private static CrDeckCard BattleCard(CardResponse c, int levelCap) => new()
    {
        Id = c.Id,
        Name = c.Name,
        Level = c.Level,
        MaxLevel = c.MaxLevel,
        IconUrl = CardIcon(c.IconUrls),
        EvolutionLevel = c.EvolutionLevel,
        MaxEvolutionLevel = c.MaxEvolutionLevel,
        EvoIconUrl = c.IconUrls?.EvolutionMedium,
        GameLevel = levelCap > 0 && c.MaxLevel > 0 ? c.Level + (levelCap - c.MaxLevel) : 0,
        Form = Math.Clamp(c.EvolutionLevel, 0, 2),
        ElixirCost = c.ElixirCost,
    };

    private static CrBattleSide Side(BattlePlayer p, int levelCap) => new(
        Tag: p.Tag,
        Name: p.Name,
        ClanTag: p.Clan?.Tag,
        ClanName: p.Clan?.Name,
        ClanBadgeId: p.Clan?.BadgeId,
        StartingTrophies: p.StartingTrophies,
        TrophyChange: p.TrophyChange,
        ElixirLeaked: p.ElixirLeaked,
        KingHp: p.KingTowerHitPoints,
        PrincessHp: p.PrincessTowersHitPoints,
        GlobalRank: p.GlobalRank,
        TowerTroop: p.SupportCards?.FirstOrDefault() is { } troop ? BattleCard(troop, levelCap) : null);

    private record BattlelogEntry(
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("battleTime")] string? BattleTime,
        [property: JsonPropertyName("boatBattleWon")] bool? BoatBattleWon,
        [property: JsonPropertyName("team")] List<BattlePlayer>? Team,
        [property: JsonPropertyName("opponent")] List<BattlePlayer>? Opponent,
        // Для отчёта о матче. Необязательные: в старых режимах их нет.
        [property: JsonPropertyName("gameMode")] BattleGameModeRef? GameMode = null,
        [property: JsonPropertyName("arena")] BattleArenaRef? Arena = null,
        [property: JsonPropertyName("deckSelection")] string? DeckSelection = null,
        [property: JsonPropertyName("leagueNumber")] int? LeagueNumber = null);

    private record BattleGameModeRef(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("name")] string? Name = null);

    private record BattleArenaRef(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("name")] string? Name = null);

    private record BattleClanRef(
        [property: JsonPropertyName("tag")] string? Tag = null,
        [property: JsonPropertyName("name")] string? Name = null,
        [property: JsonPropertyName("badgeId")] int? BadgeId = null);

    private record BattlePlayer(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("crowns")] int Crowns,
        // Колода в ответе была всегда — просто раньше её выбрасывали за ненадобностью
        [property: JsonPropertyName("cards")] List<CardResponse>? Cards = null,
        // Для разбора боёв. Необязательные: в части режимов API их не присылает, и
        // отсутствие поля не должно ронять разбор всего журнала.
        [property: JsonPropertyName("elixirLeaked")] double? ElixirLeaked = null,
        [property: JsonPropertyName("trophyChange")] int? TrophyChange = null,
        [property: JsonPropertyName("startingTrophies")] int? StartingTrophies = null,
        [property: JsonPropertyName("kingTowerHitPoints")] int? KingTowerHitPoints = null,
        [property: JsonPropertyName("princessTowersHitPoints")] List<int>? PrincessTowersHitPoints = null,
        [property: JsonPropertyName("globalRank")] int? GlobalRank = null,
        [property: JsonPropertyName("clan")] BattleClanRef? Clan = null,
        [property: JsonPropertyName("supportCards")] List<CardResponse>? SupportCards = null);

    private record NamedEntity([property: JsonPropertyName("name")] string Name);
    private record ClanProfile([property: JsonPropertyName("clanWarTrophies")] int? ClanWarTrophies);

    private record PlayerWithClan([property: JsonPropertyName("clan")] ClanRef? Clan);
    private record ClanRef(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("name")] string Name = "");
    private record ClanMembersResponse([property: JsonPropertyName("items")] List<ClanMember>? Items);
    private record ClanMember(
        [property: JsonPropertyName("tag")] string Tag,
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("trophies")] int Trophies = 0,
        [property: JsonPropertyName("name")] string Name = "",
        [property: JsonPropertyName("donations")] int Donations = 0);
}
