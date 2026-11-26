using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Domain.Entities;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>R20 — kho dữ liệu tài sản/bảo trì trên <see cref="ProductionDbContext"/>.</summary>
public class MaintenanceStore : IMaintenanceStore
{
    private readonly ProductionDbContext _db;

    public MaintenanceStore(ProductionDbContext db) => _db = db;

    public Task<EquipmentAsset?> GetAssetAsync(Guid id, CancellationToken ct = default)
        => _db.EquipmentAssets.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<EquipmentAsset?> GetAssetByCodeAsync(string assetCode, CancellationToken ct = default)
        => _db.EquipmentAssets.FirstOrDefaultAsync(a => a.AssetCode == assetCode, ct);

    public Task<EquipmentAsset?> GetActiveAssetOnStationAsync(Guid stationId, CancellationToken ct = default)
        => _db.EquipmentAssets.FirstOrDefaultAsync(a => a.StationId == stationId && a.IsActive, ct);

    public async Task<(IReadOnlyList<EquipmentAsset> Items, int Total)> QueryAssetsAsync(AssetQuery query, CancellationToken ct = default)
    {
        var q = _db.EquipmentAssets.AsQueryable();
        if (query.StationId is { } station) q = q.Where(a => a.StationId == station);
        if (query.Status is { } status) q = q.Where(a => a.Status == status);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var kw = query.Search.Trim().ToLower();
            q = q.Where(a => a.AssetCode.ToLower().Contains(kw) || a.Name.ToLower().Contains(kw)
                             || (a.SerialNumber != null && a.SerialNumber.ToLower().Contains(kw)));
        }
        var total = await q.CountAsync(ct);
        var page = Math.Max(1, query.Page);
        var size = query.PageSize <= 0 ? 50 : query.PageSize;
        var items = await q.OrderBy(a => a.AssetCode)
            .Skip(size == int.MaxValue ? 0 : (page - 1) * size)
            .Take(size == int.MaxValue ? int.MaxValue : size)
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<EquipmentAsset>> GetAssetsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
        => await _db.EquipmentAssets.Where(a => ids.Contains(a.Id)).ToListAsync(ct);

    public void AddAsset(EquipmentAsset asset) => _db.EquipmentAssets.Add(asset);
    public void RemoveAsset(EquipmentAsset asset) => _db.EquipmentAssets.Remove(asset);
    public void AddHistory(EquipmentAssetHistory history) => _db.EquipmentAssetHistories.Add(history);

    public async Task<IReadOnlyList<EquipmentAssetHistory>> GetHistoryAsync(Guid assetId, CancellationToken ct = default)
        => await _db.EquipmentAssetHistories.AsNoTracking().Where(h => h.AssetId == assetId)
            .OrderByDescending(h => h.CreatedAtUtc).Take(500).ToListAsync(ct);

    public Task<bool> HasOpenOrdersAsync(Guid assetId, CancellationToken ct = default)
        => _db.MaintenanceOrders.AnyAsync(o => o.AssetId == assetId
                                               && (o.Status == MaintenanceOrderStatus.Open || o.Status == MaintenanceOrderStatus.InProgress), ct);

    public Task<MaintenancePlan?> GetPlanAsync(Guid id, CancellationToken ct = default)
        => _db.MaintenancePlans.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<MaintenancePlan?> GetPlanByCodeAsync(string code, CancellationToken ct = default)
        => _db.MaintenancePlans.FirstOrDefaultAsync(p => p.Code == code, ct);

    public async Task<IReadOnlyList<MaintenancePlan>> QueryPlansAsync(Guid? assetId, bool activeOnly, CancellationToken ct = default)
    {
        var q = _db.MaintenancePlans.AsQueryable();
        if (assetId is { } id) q = q.Where(p => p.AssetId == id);
        if (activeOnly) q = q.Where(p => p.IsActive);
        return await q.OrderBy(p => p.Code).ToListAsync(ct);
    }

    public void AddOrder(MaintenanceOrder order) => _db.MaintenanceOrders.Add(order);
    public void AddPlan(MaintenancePlan plan) => _db.MaintenancePlans.Add(plan);
    public void RemovePlan(MaintenancePlan plan) => _db.MaintenancePlans.Remove(plan);

    public Task<MaintenanceOrder?> GetOrderAsync(Guid id, CancellationToken ct = default)
        => _db.MaintenanceOrders.FirstOrDefaultAsync(o => o.Id == id, ct);

    public async Task<IReadOnlyList<MaintenanceOrder>> QueryOrdersAsync(OrderQuery query, CancellationToken ct = default)
    {
        var q = _db.MaintenanceOrders.AsQueryable();
        if (query.AssetId is { } assetId) q = q.Where(o => o.AssetId == assetId);
        if (query.StationId is { } station) q = q.Where(o => o.StationIdSnapshot == station);
        if (query.Status is { } status) q = q.Where(o => o.Status == status);
        if (query.Type is { } type) q = q.Where(o => o.Type == type);
        if (query.From is { } from) q = q.Where(o => o.RequestedAtUtc >= from);
        if (query.To is { } to) q = q.Where(o => o.RequestedAtUtc < to);
        return await q.OrderByDescending(o => o.RequestedAtUtc).Take(20_000).ToListAsync(ct);
    }

    public Task<int> CountOrdersCreatedOnAsync(DateTimeOffset day, CancellationToken ct = default)
    {
        var start = new DateTimeOffset(day.UtcDateTime.Date, TimeSpan.Zero);
        return _db.MaintenanceOrders.CountAsync(o => o.RequestedAtUtc >= start && o.RequestedAtUtc < start.AddDays(1), ct);
    }

    public async Task<IReadOnlyList<CalibrationDueRow>> GetCalibrationDueAsync(int year, CancellationToken ct = default)
        => await Task.FromResult<IReadOnlyList<CalibrationDueRow>>([]);

    public Task SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
}
