using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence.Repositories;

public class ActivityRepository(AppDbContext db) : IActivityRepository
{
    public async Task TouchAsync(int playerId, string dayUtc, bool isAction, CancellationToken ct = default)
    {
        var row = await db.ActivityDays
            .FirstOrDefaultAsync(a => a.PlayerId == playerId && a.DayUtc == dayUtc, ct);

        if (row is null)
        {
            db.ActivityDays.Add(new ActivityDay
            {
                PlayerId = playerId,
                DayUtc = dayUtc,
                Actions = isAction ? 1 : 0,
                FirstSeenUtc = DateTime.UtcNow,
            });
        }
        else if (isAction)
        {
            row.Actions++;
        }
        else
        {
            return;   // заход уже отмечен, писать нечего
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Два запроса от одного человека пришли одновременно и оба не нашли строку —
            // уникальный индекс отбил второй. Это ровно та ситуация, ради которой он и
            // стоит: счётчик посещаемости не повод ронять запрос пользователя.
            db.ChangeTracker.Clear();
        }
    }

    public async Task<(int Active, int Acting)> CountUniqueAsync(string sinceDayUtc, CancellationToken ct = default)
    {
        // Строки игрока одного человека склеиваем по Telegram; без Telegram - по строке игрока
        var rows = await (
            from a in db.ActivityDays.AsNoTracking()
            where string.Compare(a.DayUtc, sinceDayUtc) >= 0
            join p in db.Players on a.PlayerId equals p.Id into pj
            from p in pj.DefaultIfEmpty()
            select new { Tg = p == null ? null : p.TelegramUserId, a.PlayerId, a.Actions })
            .ToListAsync(ct);
        var people = rows.Select(r => r.Tg ?? -r.PlayerId);
        var acting = rows.Where(r => r.Actions > 0).Select(r => r.Tg ?? -r.PlayerId);
        return (people.Distinct().Count(), acting.Distinct().Count());
    }

    public async Task<Dictionary<string, (int Active, int Acting)>> GetDailyAsync(
        string sinceDayUtc, CancellationToken ct = default)
    {
        // Даты в формате yyyy-MM-dd сравниваются как строки в том же порядке, что и
        // как даты, — поэтому обходимся без разбора на стороне БД.
        var rows = await db.ActivityDays.AsNoTracking()
            .Where(a => string.Compare(a.DayUtc, sinceDayUtc) >= 0)
            .GroupBy(a => a.DayUtc)
            .Select(g => new
            {
                Day = g.Key,
                Active = g.Count(),
                Acting = g.Count(a => a.Actions > 0),
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.Day, r => (r.Active, r.Acting));
    }

    public async Task<List<(int PlayerId, string DayUtc)>> GetAllDaysAsync(CancellationToken ct = default)
    {
        var rows = await db.ActivityDays.AsNoTracking()
            .Select(a => new { a.PlayerId, a.DayUtc })
            .ToListAsync(ct);
        return rows.Select(r => (r.PlayerId, r.DayUtc)).ToList();
    }
}
