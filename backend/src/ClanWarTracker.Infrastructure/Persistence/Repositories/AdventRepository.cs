using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence.Repositories;

public class AdventRepository(AppDbContext db) : IAdventRepository
{
    public Task<List<int>> GetOpenedAsync(long telegramUserId, CancellationToken ct = default) =>
        db.AdventOpens.AsNoTracking()
            .Where(a => a.TelegramUserId == telegramUserId)
            .OrderBy(a => a.Day)
            .Select(a => a.Day)
            .ToListAsync(ct);

    public async Task<bool> TryAddAsync(long telegramUserId, int day, DateTime openedUtc, CancellationToken ct = default)
    {
        if (await db.AdventOpens.AnyAsync(a => a.TelegramUserId == telegramUserId && a.Day == day, ct))
            return false;
        var row = new AdventOpen { TelegramUserId = telegramUserId, Day = day, OpenedUtc = openedUtc };
        db.AdventOpens.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Двойной тап: то же окошко записал соседний запрос
            db.Entry(row).State = EntityState.Detached;
            return false;
        }
    }

    public Task<int> OpenersAsync(int day, CancellationToken ct = default) =>
        db.AdventOpens.CountAsync(a => a.Day == day, ct);

    public Task<int> PlayersAsync(CancellationToken ct = default) =>
        db.AdventOpens.Select(a => a.TelegramUserId).Distinct().CountAsync(ct);
}
