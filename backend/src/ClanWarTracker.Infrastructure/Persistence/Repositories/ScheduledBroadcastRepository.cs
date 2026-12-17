using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence.Repositories;

public class ScheduledBroadcastRepository(AppDbContext db) : IScheduledBroadcastRepository
{
    public async Task AddAsync(ScheduledBroadcast b, CancellationToken ct = default)
    {
        db.ScheduledBroadcasts.Add(b);
        await db.SaveChangesAsync(ct);
    }

    public Task<ScheduledBroadcast?> GetAsync(int id, CancellationToken ct = default) =>
        db.ScheduledBroadcasts.FirstOrDefaultAsync(b => b.Id == id, ct);

    public Task<List<ScheduledBroadcast>> RecentAsync(int take, CancellationToken ct = default) =>
        db.ScheduledBroadcasts.AsNoTracking().OrderByDescending(b => b.SendAtUtc).Take(take).ToListAsync(ct);

    public Task<List<ScheduledBroadcast>> DueAsync(DateTime nowUtc, CancellationToken ct = default) =>
        db.ScheduledBroadcasts.Where(b => b.Status == "pending" && b.SendAtUtc <= nowUtc).OrderBy(b => b.SendAtUtc).ToListAsync(ct);

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}
