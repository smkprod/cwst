using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence.Repositories;

public class ClanChallengeRepository(AppDbContext db) : IClanChallengeRepository
{
    public async Task AddAsync(ClanChallenge c, CancellationToken ct = default)
    {
        db.ClanChallenges.Add(c);
        await db.SaveChangesAsync(ct);
    }

    public Task<ClanChallenge?> GetLatestAsync(int clanId, CancellationToken ct = default) =>
        db.ClanChallenges.Where(c => c.ClanId == clanId).OrderByDescending(c => c.Id).FirstOrDefaultAsync(ct);

    public Task<List<ClanChallenge>> GetActiveAsync(CancellationToken ct = default) =>
        db.ClanChallenges.Where(c => c.Status == "active").ToListAsync(ct);

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}
