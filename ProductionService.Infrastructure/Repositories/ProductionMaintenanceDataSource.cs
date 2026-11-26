using Microsoft.EntityFrameworkCore;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>Đọc dữ liệu OEE/dừng máy trực tiếp trong bounded context Production.</summary>
public sealed class ProductionMaintenanceDataSource : IProductionServiceClient
{
    private readonly ProductionDbContext _db;

    public ProductionMaintenanceDataSource(ProductionDbContext db) => _db = db;

    public bool IsConfigured => true;

    public async Task<IReadOnlyList<OeeResultRow>> GetOeeResultsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default) => await _db.OeeResults.AsNoTracking()
        .Where(x => x.StationId == stationId && x.PeriodEndUtc > from && x.PeriodStartUtc < to)
        .Select(x => new OeeResultRow(x.StationId, x.PeriodStartUtc, x.PeriodEndUtc, x.AptSec))
        .ToListAsync(ct);

    public async Task<IReadOnlyList<BreakdownEvent>> GetBreakdownsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default) => await _db.EquipmentStateEvents.AsNoTracking()
        .Where(x => x.StationId == stationId && x.State == EquipmentState.Down && x.StartedAtUtc < to
                    && (x.EndedAtUtc == null || x.EndedAtUtc > from))
        .Select(x => new BreakdownEvent(x.Id, x.StartedAtUtc, x.EndedAtUtc,
            x.EndedAtUtc == null ? 0 : (x.EndedAtUtc.Value - x.StartedAtUtc).TotalSeconds))
        .ToListAsync(ct);
}
