using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;
using ProductionService.Infrastructure.Persistence.Entities;

namespace ProductionService.Infrastructure.Repositories;

public class ProductionOrderRepository : IProductionOrderRepository
{
    private readonly ProductionDbContext _db;

    public ProductionOrderRepository(ProductionDbContext db) => _db = db;

    public async Task<ProductionOrder?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return null;
        var e = await _db.ProductionOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == g, ct);
        return e is null ? null : Map(e);
    }

    public async Task<IReadOnlyList<ProductionOrder>> GetAllAsync(
        ProductionOrderStatus? status, string? partId, string? search, CancellationToken ct = default)
    {
        var q = _db.ProductionOrders.AsNoTracking().AsQueryable();
        if (status.HasValue) q = q.Where(x => x.Status == (int)status.Value);
        if (!string.IsNullOrWhiteSpace(partId) && Guid.TryParse(partId, out var pg))
            q = q.Where(x => x.PartId == pg);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var kw = search.Trim().ToLower();
            q = q.Where(x => x.OrderNo.ToLower().Contains(kw));
        }
        var list = await q.OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task CreateAsync(ProductionOrder model, CancellationToken ct = default)
    {
        var e = new ProductionOrderEntity
        {
            Id = model.Id == Guid.Empty ? Guid.NewGuid() : model.Id,
            OrderNo = model.OrderNo,
            PartId = model.PartId,
            Quantity = model.Quantity,
            Unit = model.Unit,
            DueDateUtc = model.DueDateUtc,
            Status = (int)model.Status,
            RoutingId = model.RoutingId,
            BomId = model.BomId,
            MrpSuggestionId = model.MrpSuggestionId,
            Note = model.Note,
            Priority = model.Priority,
            PlannedStartUtc = model.PlannedStartUtc,
            CreatedByUserId = model.CreatedByUserId,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _db.ProductionOrders.AddAsync(e, ct);
        await _db.SaveChangesAsync(ct);
        model.Id = e.Id;
        model.CreatedAtUtc = e.CreatedAtUtc;
    }

    public async Task<bool> UpdateAsync(ProductionOrder model, CancellationToken ct = default)
    {
        var e = await _db.ProductionOrders.FirstOrDefaultAsync(x => x.Id == model.Id, ct);
        if (e is null) return false;

        e.Quantity = model.Quantity;
        e.Unit = model.Unit;
        e.DueDateUtc = model.DueDateUtc;
        e.RoutingId = model.RoutingId;
        e.BomId = model.BomId;
        e.Note = model.Note;
        e.Priority = model.Priority;
        e.PlannedStartUtc = model.PlannedStartUtc;
        e.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> SetStatusAsync(string id, ProductionOrderStatus status, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return false;
        var e = await _db.ProductionOrders.FirstOrDefaultAsync(x => x.Id == g, ct);
        if (e is null) return false;

        e.Status = (int)status;
        if (status == ProductionOrderStatus.Released) e.ReleasedAtUtc = DateTimeOffset.UtcNow;
        if (status == ProductionOrderStatus.Completed) e.CompletedAtUtc = DateTimeOffset.UtcNow;
        e.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return false;
        var e = await _db.ProductionOrders.FirstOrDefaultAsync(x => x.Id == g, ct);
        if (e is null || e.Status != (int)ProductionOrderStatus.Planned) return false; // chỉ xóa khi còn Planned

        _db.ProductionOrders.Remove(e);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<int> CountCreatedTodayAsync(CancellationToken ct = default)
    {
        var today = DateTimeOffset.UtcNow.Date;
        return await _db.ProductionOrders.CountAsync(x => x.CreatedAtUtc >= today, ct);
    }

    internal static ProductionOrder Map(ProductionOrderEntity e) => new()
    {
        Id = e.Id,
        OrderNo = e.OrderNo,
        PartId = e.PartId,
        Quantity = e.Quantity,
        Unit = e.Unit,
        DueDateUtc = e.DueDateUtc,
        Status = (ProductionOrderStatus)e.Status,
        RoutingId = e.RoutingId,
        BomId = e.BomId,
        MrpSuggestionId = e.MrpSuggestionId,
        Note = e.Note,
        ReleasedAtUtc = e.ReleasedAtUtc,
        CompletedAtUtc = e.CompletedAtUtc,
        CreatedAtUtc = e.CreatedAtUtc,
        UpdatedAtUtc = e.UpdatedAtUtc,
        Priority = e.Priority,
        PlannedStartUtc = e.PlannedStartUtc,
        ActualStartUtc = e.ActualStartUtc,
        GoodQty = e.GoodQty,
        ScrapQty = e.ScrapQty,
        ReworkQty = e.ReworkQty,
        HoldReason = e.HoldReason,
        HeldAtUtc = e.HeldAtUtc,
        StatusBeforeHold = (ProductionOrderStatus?)e.StatusBeforeHold,
        CreatedByUserId = e.CreatedByUserId,
        ReleasedByUserId = e.ReleasedByUserId
    };

    /// <summary>R14 — chép trạng thái thực thi (vòng đời, Hold, số lượng) sang entity đang được track.</summary>
    internal static void CopyExecutionState(ProductionOrder m, ProductionOrderEntity e)
    {
        e.Status = (int)m.Status;
        e.ReleasedAtUtc = m.ReleasedAtUtc;
        e.ReleasedByUserId = m.ReleasedByUserId;
        e.CompletedAtUtc = m.CompletedAtUtc;
        e.ActualStartUtc = m.ActualStartUtc;
        e.GoodQty = m.GoodQty;
        e.ScrapQty = m.ScrapQty;
        e.ReworkQty = m.ReworkQty;
        e.HoldReason = m.HoldReason;
        e.HeldAtUtc = m.HeldAtUtc;
        e.StatusBeforeHold = (int?)m.StatusBeforeHold;
        e.UpdatedAtUtc = m.UpdatedAtUtc;
    }
}
