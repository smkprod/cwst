using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence.Repositories;

public class ClanFunRepository(AppDbContext db) : IClanFunRepository
{
    public async Task AddAsync(ClanFunEvent e, CancellationToken ct = default)
    {
        db.ClanFunEvents.Add(e);
        await db.SaveChangesAsync(ct);
    }

    public Task<List<ClanFunEvent>> SinceAsync(int clanId, DateTime sinceUtc, CancellationToken ct = default) =>
        db.ClanFunEvents.AsNoTracking()
            .Where(e => e.ClanId == clanId && e.CreatedUtc >= sinceUtc)
            .OrderByDescending(e => e.CreatedUtc)
            .ToListAsync(ct);
}
