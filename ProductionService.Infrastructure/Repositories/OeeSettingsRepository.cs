using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>R32 — bảng <c>oee_settings</c>.</summary>
public class OeeSettingsRepository : IOeeSettingsRepository
{
    private readonly ProductionDbContext _db;

    public OeeSettingsRepository(ProductionDbContext db) => _db = db;

    public async Task<IReadOnlyList<OeeSettings>> GetAllAsync(CancellationToken ct = default)
        => await _db.OeeSettings.AsNoTracking().ToListAsync(ct);

    public async Task UpsertAsync(OeeSettings settings, CancellationToken ct = default)
    {
        var existing = await _db.OeeSettings.FirstOrDefaultAsync(x => x.StationId == settings.StationId, ct);
        if (existing is null) _db.OeeSettings.Add(settings);
        else
        {
            settings.Id = existing.Id;
            _db.Entry(existing).CurrentValues.SetValues(settings);
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid stationId, CancellationToken ct = default)
        => await _db.OeeSettings.Where(x => x.StationId == stationId).ExecuteDeleteAsync(ct) > 0;
}
