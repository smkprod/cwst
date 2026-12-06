using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Новогодний календарь: 26 окошек с 6 по 31 декабря. Открыть можно только окошко
/// сегодняшнего дня - пропустил день, окошко сгорело. Что внутри (персонаж и
/// предсказание), знает фронт; сервер помнит открытия и выдаёт Плюс за серию.
/// </summary>
public class AdventUseCase(IAdventRepository advent, PlusAccess plus, IPlayerRepository players)
{
    public const int Total = 26;

    /// <summary>Первое окошко: 6 декабря, полночь по Киеву (зимой UTC+2); последнее - 31 декабря.</summary>
    public static readonly DateTime StartUtc = new(2026, 12, 5, 22, 0, 0, DateTimeKind.Utc);

    public static DateTime EndUtc => StartUtc.AddDays(Total);

    /// <summary>Сколько окошек открыто → сколько дней Плюса. Даётся один раз, на этом окошке.</summary>
    public static readonly IReadOnlyList<Milestone> Milestones = [new(5, 1), new(12, 2), new(20, 4)];

    public record Milestone(int Count, int PlusDays);

    public static bool Open(DateTime nowUtc) => nowUtc >= StartUtc && nowUtc < EndUtc;

    /// <summary>Номер сегодняшнего окошка; 0 - календарь ещё не начался или уже кончился.</summary>
    public static int TodayOf(DateTime nowUtc) => Open(nowUtc) ? (int)((nowUtc - StartUtc).TotalDays) + 1 : 0;

    /// <param name="Today">Окошко, которое можно открыть сейчас; 0 - календарь закрыт.</param>
    /// <param name="NextUtc">Когда откроется следующее окошко.</param>
    public record Status(bool Open, DateTime StartUtc, DateTime EndUtc, int Total, int Today, DateTime? NextUtc,
        List<int> Opened, IReadOnlyList<Milestone> Milestones, int OpenersToday, int Players);

    public Task<Status> StatusAsync(long telegramUserId, CancellationToken ct = default) =>
        StatusAtAsync(telegramUserId, DateTime.UtcNow, ct);

    public async Task<Status> StatusAtAsync(long telegramUserId, DateTime nowUtc, CancellationToken ct = default)
    {
        var today = TodayOf(nowUtc);
        DateTime? next = today is > 0 and < Total ? StartUtc.AddDays(today) : nowUtc < StartUtc ? StartUtc : null;
        return new Status(today > 0, StartUtc, EndUtc, Total, today, next,
            await advent.GetOpenedAsync(telegramUserId, ct), Milestones,
            today > 0 ? await advent.OpenersAsync(today, ct) : 0, await advent.PlayersAsync(ct));
    }

    /// <param name="IsNew">Окошко открыто впервые.</param>
    /// <param name="RewardDays">Сколько дней Плюса дали за это открытие; null - награды не было.</param>
    /// <param name="RewardUntil">До какого числа теперь Плюс.</param>
    public record OpenResult(bool IsNew, int Day, int OpenedCount, int? RewardDays, DateTime? RewardUntil, List<int> Opened);

    /// <summary>Открыть окошко. null - не его день (ещё рано, уже поздно или календарь закрыт).</summary>
    public Task<OpenResult?> OpenAsync(long telegramUserId, int day, CancellationToken ct = default) =>
        OpenAtAsync(telegramUserId, day, DateTime.UtcNow, ct);

    public async Task<OpenResult?> OpenAtAsync(long telegramUserId, int day, DateTime nowUtc, CancellationToken ct = default)
    {
        if (day < 1 || day != TodayOf(nowUtc)) return null;

        var isNew = await advent.TryAddAsync(telegramUserId, day, nowUtc, ct);
        var opened = await advent.GetOpenedAsync(telegramUserId, ct);
        int? days = null;
        DateTime? until = null;
        // Награда - ровно на окошке, которым набралась серия: вставка уникальна, такое окошко бывает один раз
        if (isNew && Milestones.FirstOrDefault(m => m.Count == opened.Count) is { } hit)
        {
            var player = await players.GetByTelegramIdAsync(telegramUserId, ct);
            days = hit.PlusDays;
            until = await plus.GrantAsync(telegramUserId, hit.PlusDays, Entitlement.Sources.Advent, player?.PlayerTag, 0, null, ct);
        }
        return new OpenResult(isNew, day, opened.Count, days, until, opened);
    }
}
