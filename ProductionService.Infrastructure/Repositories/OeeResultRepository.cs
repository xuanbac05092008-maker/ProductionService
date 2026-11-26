using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>R16 — bảng <c>oee_results</c>.</summary>
public class OeeResultRepository : IOeeResultRepository
{
    private readonly ProductionDbContext _db;

    public OeeResultRepository(ProductionDbContext db) => _db = db;

    public async Task<bool> UpsertAsync(OeeResult result, bool force = false, CancellationToken ct = default)
    {
        var existing = await _db.OeeResults.FirstOrDefaultAsync(x => x.StationId == result.StationId && x.ShiftDate == result.ShiftDate
                                                                     && x.ShiftConfigId == result.ShiftConfigId, ct);
        if (existing is null)
        {
            result.Id = result.Id == Guid.Empty ? Guid.NewGuid() : result.Id;
            result.CalcVersion = 1;
            _db.OeeResults.Add(result);
        }
        else
        {
            if (existing.IsFinal && !force) return false; // ca đã chốt: chỉ PR21 (quyền Oee.Config) tính lại
            result.Id = existing.Id;
            result.CalcVersion = existing.CalcVersion + 1;
            _db.Entry(existing).CurrentValues.SetValues(result);
        }
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<OeeResult>> QueryAsync(IReadOnlyCollection<Guid>? stationIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var q = _db.OeeResults.AsNoTracking().Where(x => x.PeriodStartUtc >= from && x.PeriodStartUtc < to);
        if (stationIds is not null) q = q.Where(x => stationIds.Contains(x.StationId));
        return await q.OrderBy(x => x.PeriodStartUtc).ThenBy(x => x.StationId).ToListAsync(ct);
    }
}
