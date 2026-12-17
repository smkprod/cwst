using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence.Repositories;

public class PlayerAccountRepository(AppDbContext db) : IPlayerAccountRepository
{
    public Task<List<PlayerAccount>> GetAsync(long telegramUserId, CancellationToken ct = default) =>
        db.PlayerAccounts.AsNoTracking().Where(a => a.TelegramUserId == telegramUserId).OrderBy(a => a.AddedUtc).ToListAsync(ct);

    public async Task<bool> UpsertAsync(long telegramUserId, string playerTag, string name, CancellationToken ct = default)
    {
        var row = await db.PlayerAccounts.FirstOrDefaultAsync(a => a.TelegramUserId == telegramUserId && a.PlayerTag == playerTag, ct);
        if (row is not null)
        {
            if (row.Name != name) { row.Name = name; await db.SaveChangesAsync(ct); }
            return false;
        }
        row = new PlayerAccount { TelegramUserId = telegramUserId, PlayerTag = playerTag, Name = name, AddedUtc = DateTime.UtcNow };
        db.PlayerAccounts.Add(row);
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException) { db.Entry(row).State = EntityState.Detached; return false; }
    }

    public async Task<bool> RemoveAsync(long telegramUserId, string playerTag, CancellationToken ct = default)
    {
        var row = await db.PlayerAccounts.FirstOrDefaultAsync(a => a.TelegramUserId == telegramUserId && a.PlayerTag == playerTag, ct);
        if (row is null) return false;
        db.PlayerAccounts.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
