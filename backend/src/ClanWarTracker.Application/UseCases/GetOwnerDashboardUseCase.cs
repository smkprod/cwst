using ClanWarTracker.Application.DTOs;
using ClanWarTracker.Domain.Enums;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Панель владельца: сводка по сервису и список кланов. Считает только по данным БД
/// (без обращений к CR API), поэтому открывается быстро даже при сотнях кланов.
/// Детали конкретного клана — отдельно, в GetOwnerClanDetailUseCase.
/// </summary>
public class GetOwnerDashboardUseCase(
    IClanRepository clans,
    IPlayerRepository players,
    IWarSnapshotRepository snapshots,
    IRespectRepository respects,
    IActivityRepository activity,
    IQuestRepository quests)
{
    /// <summary>Клан считается живым, если снимок войны обновлялся за это окно.</summary>
    private static readonly TimeSpan ActiveWindow = TimeSpan.FromDays(7);

    public async Task<OwnerStatsDto> GetStatsAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var allClans = await clans.GetAllAsync(ct);
        var allPlayers = await players.GetAllLinkedAsync(ct);
        var lastSeen = await snapshots.GetLastCapturedByClanAsync(ct);

        var week = now - ActiveWindow;
        var month = now.AddDays(-30);

        var active = allClans.Count(c => lastSeen.TryGetValue(c.Id, out var t) && t >= week);

        // Рост считаем только по записям с известной датой: у подключённых до появления
        // поля даты нет, и записывать их в «новые» или в «старые» одинаково неверно.
        var clansDated = allClans.Where(c => c.CreatedAtUtc is not null).ToList();
        var usersDated = allPlayers.Where(p => p.CreatedAtUtc is not null).ToList();

        var respects7d = await respects.CountSinceAsync(week, ct);
        var quest = await DailyQuestsUseCase.StatsAsync(quests, ct);

        // Окна те же, что у графика: последние 30 и 90 дней включая сегодня
        var unique30 = await activity.CountUniqueAsync(DateOnly.FromDateTime(now.AddDays(-29)).ToString("yyyy-MM-dd"), ct);
        var unique90 = await activity.CountUniqueAsync(DateOnly.FromDateTime(now.AddDays(-(SignupWindowDays - 1))).ToString("yyyy-MM-dd"), ct);

        return new OwnerStatsDto(
            TotalClans: allClans.Count,
            ChatsWithBot: allClans.Count(c => c.TelegramChatId != 0),
            ActiveClans7d: active,
            SilentClans: allClans.Count - active,

            TotalLinkedUsers: allPlayers.Count,
            UsersWithClan: allPlayers.Count(p => p.ClanId.HasValue),
            UsersWithoutClan: allPlayers.Count(p => !p.ClanId.HasValue),
            UsersWithUsername: allPlayers.Count(p => !string.IsNullOrEmpty(p.TelegramUsername)),
            // Привязанный лидером человек тегается в чате, но в ЛС ему не написать,
            // пока он сам не нажмёт «Старт». Для рассылки это разные числа.
            UsersReachableByDm: allPlayers.Count(p => p.TelegramUserId.HasValue),
            InvitedUsers: allPlayers.Count(p => p.ReferrerTelegramUserId.HasValue),

            NewClans7d: clansDated.Count(c => c.CreatedAtUtc >= week),
            NewClans30d: clansDated.Count(c => c.CreatedAtUtc >= month),
            NewUsers7d: usersDated.Count(p => p.CreatedAtUtc >= week),
            NewUsers30d: usersDated.Count(p => p.CreatedAtUtc >= month),
            ClansWithKnownDate: clansDated.Count,
            UsersWithKnownDate: usersDated.Count,

            Respects7d: respects7d,
            QuestsStartedToday: quest.StartedToday,
            QuestsCompletedToday: quest.CompletedToday,
            QuestStreak3: quest.Streak3,
            QuestStreak7: quest.Streak7,
            QuestPlusDays30: quest.PlusDays30,
            AvgLinkedPerClan: allClans.Count == 0
                ? 0
                : Math.Round((double)allPlayers.Count(p => p.ClanId.HasValue) / allClans.Count, 1),

            Signups: DailySignups(usersDated, clansDated, now,
                await activity.GetDailyAsync(
                    DateOnly.FromDateTime(now.AddDays(-(SignupWindowDays - 1))).ToString("yyyy-MM-dd"), ct)),
            ActiveUnique30: unique30.Active, ActingUnique30: unique30.Acting,
            ActiveUnique90: unique90.Active, ActingUnique90: unique90.Acting);
    }

    /// <summary>Окно графика прихода. 90 дней — видно и всплеск, и фон вокруг него.</summary>
    private const int SignupWindowDays = 90;

    /// <summary>
    /// Приход по дням. Считается по уже загруженным спискам — второй проход по базе
    /// ради девяноста чисел не нужен.
    ///
    /// Пустые дни заполняются нулями намеренно: если отдавать только дни с приходом,
    /// график поставит их вплотную, и неделя тишины будет выглядеть так же, как
    /// неделя ежедневных привязок.
    /// </summary>
    private static List<SignupPointDto> DailySignups(
        List<Domain.Entities.Player> usersDated, List<Domain.Entities.Clan> clansDated, DateTime now,
        Dictionary<string, (int Active, int Acting)> active)
    {
        var first = DateOnly.FromDateTime(now.AddDays(-(SignupWindowDays - 1)));

        var byDay = usersDated
            .Where(p => p.CreatedAtUtc >= now.AddDays(-SignupWindowDays))
            .GroupBy(p => DateOnly.FromDateTime(p.CreatedAtUtc!.Value))
            .ToDictionary(g => g.Key, g => g.Count());

        var clansByDay = clansDated
            .Where(c => c.CreatedAtUtc >= now.AddDays(-SignupWindowDays))
            .GroupBy(c => DateOnly.FromDateTime(c.CreatedAtUtc!.Value))
            .ToDictionary(g => g.Key, g => g.Count());

        return Enumerable.Range(0, SignupWindowDays)
            .Select(i => first.AddDays(i))
            .Select(d =>
            {
                // Журнал активности ведётся с момента, когда мы начали его писать:
                // за более ранние дни здесь честные нули, а не выдуманные числа.
                var seen = active.GetValueOrDefault(d.ToString("yyyy-MM-dd"));
                return new SignupPointDto(
                    d,
                    byDay.GetValueOrDefault(d),
                    clansByDay.GetValueOrDefault(d),
                    seen.Active,
                    seen.Acting);
            })
            .ToList();
    }

    public async Task<List<OwnerClanDto>> GetClansAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var allClans = await clans.GetAllAsync(ct);
        var allPlayers = await players.GetAllLinkedAsync(ct);
        var lastSeen = await snapshots.GetLastCapturedByClanAsync(ct);

        var linkedByClan = allPlayers
            .Where(p => p.ClanId.HasValue)
            .GroupBy(p => p.ClanId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        return allClans
            .Select(c =>
            {
                lastSeen.TryGetValue(c.Id, out var seen);
                var last = seen == default ? (DateTime?)null : seen;

                return new OwnerClanDto(
                    Id: c.Id,
                    ClanTag: c.ClanTag,
                    Name: c.Name,
                    LinkedPlayers: linkedByClan.GetValueOrDefault(c.Id),
                    HasChat: c.TelegramChatId != 0,
                    CreatedAtUtc: c.CreatedAtUtc,
                    LastActivityUtc: last,
                    IsActive: last is not null && last >= now - ActiveWindow);
            })
            // Сначала те, кем стоит заняться: молчащие, потом остальные
            .OrderBy(c => c.IsActive)
            .ThenByDescending(c => c.LinkedPlayers)
            .ToList();
    }
}
