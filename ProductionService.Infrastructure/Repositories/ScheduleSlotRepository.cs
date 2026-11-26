using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;
using ProductionService.Infrastructure.Persistence.Entities;

namespace ProductionService.Infrastructure.Repositories;

public class ScheduleSlotRepository : IScheduleSlotRepository
{
    private readonly ProductionDbContext _db;

    public ScheduleSlotRepository(ProductionDbContext db) => _db = db;

    public async Task<ScheduleSlot?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return null;
        var e = await _db.ScheduleSlots.AsNoTracking().FirstOrDefaultAsync(x => x.Id == g, ct);
        return e is null ? null : Map(e);
    }

    public async Task<IReadOnlyList<ScheduleSlot>> GetByStationAsync(Guid stationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var list = await _db.ScheduleSlots.AsNoTracking()
            .Where(x => x.StationId == stationId && x.StartUtc < toUtc && fromUtc < x.EndUtc)
            .OrderBy(x => x.StartUtc)
            .ToListAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task<IReadOnlyList<ScheduleSlot>> GetInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var list = await _db.ScheduleSlots.AsNoTracking()
            .Where(x => x.StartUtc < toUtc && fromUtc < x.EndUtc)
            .OrderBy(x => x.StationId).ThenBy(x => x.StartUtc)
            .Take(5000)
            .ToListAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task<IReadOnlyList<ScheduleSlot>> GetByProductionOrderAsync(Guid productionOrderId, CancellationToken ct = default)
    {
        var list = await _db.ScheduleSlots.AsNoTracking()
            .Where(x => x.ProductionOrderId == productionOrderId)
            .OrderBy(x => x.StartUtc)
            .ToListAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task<bool> HasOverlapAsync(Guid stationId, DateTimeOffset startUtc, DateTimeOffset endUtc, Guid? excludeSlotId, CancellationToken ct = default)
    {
        var q = _db.ScheduleSlots.AsNoTracking()
            .Where(x => x.StationId == stationId && x.StartUtc < endUtc && startUtc < x.EndUtc);
        if (excludeSlotId.HasValue) q = q.Where(x => x.Id != excludeSlotId.Value);
        return await q.AnyAsync(ct);
    }

    public async Task CreateAsync(ScheduleSlot model, CancellationToken ct = default)
    {
        var e = new ScheduleSlotEntity
        {
            Id = model.Id == Guid.Empty ? Guid.NewGuid() : model.Id,
            ProductionOrderId = model.ProductionOrderId,
            StationId = model.StationId,
            StartUtc = model.StartUtc,
            EndUtc = model.EndUtc,
            AssignedUserId = model.AssignedUserId,
            Note = model.Note,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        await _db.ScheduleSlots.AddAsync(e, ct);
        await _db.SaveChangesAsync(ct);
        model.Id = e.Id;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return false;
        var e = await _db.ScheduleSlots.FirstOrDefaultAsync(x => x.Id == g, ct);
        if (e is null) return false;
        _db.ScheduleSlots.Remove(e);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    private static ScheduleSlot Map(ScheduleSlotEntity e) => new()
    {
        Id = e.Id,
        ProductionOrderId = e.ProductionOrderId,
        StationId = e.StationId,
        StartUtc = e.StartUtc,
        EndUtc = e.EndUtc,
        AssignedUserId = e.AssignedUserId,
        Note = e.Note,
        CreatedAtUtc = e.CreatedAtUtc
    };
}
