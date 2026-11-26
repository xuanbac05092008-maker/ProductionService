using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

public class LaborEntryRepository : ILaborEntryRepository
{
    private readonly ProductionDbContext _db;

    public LaborEntryRepository(ProductionDbContext db) => _db = db;

    public Task<LaborEntry?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.LaborEntries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<LaborEntry?> GetOpenByUserAsync(string userId, CancellationToken ct = default)
        => _db.LaborEntries.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId && x.EndUtc == null, ct);

    public async Task<IReadOnlyList<LaborEntry>> QueryAsync(Guid? productionOrderId, string? userId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken ct = default)
    {
        var q = _db.LaborEntries.AsNoTracking().AsQueryable();
        if (productionOrderId.HasValue) q = q.Where(x => x.ProductionOrderId == productionOrderId.Value);
        if (userId is not null) q = q.Where(x => x.UserId == userId);
        if (toUtc.HasValue) q = q.Where(x => x.StartUtc < toUtc.Value);
        if (fromUtc.HasValue) q = q.Where(x => x.EndUtc == null || x.EndUtc > fromUtc.Value);
        return await q.OrderByDescending(x => x.StartUtc).Take(5000).ToListAsync(ct);
    }

    public async Task CreateAsync(LaborEntry entry, CancellationToken ct = default)
    {
        await _db.LaborEntries.AddAsync(entry, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> UpdateAsync(LaborEntry entry, CancellationToken ct = default)
    {
        var e = await _db.LaborEntries.FirstOrDefaultAsync(x => x.Id == entry.Id, ct);
        if (e is null) return false;
        e.EndUtc = entry.EndUtc;
        e.Note = entry.Note;
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
