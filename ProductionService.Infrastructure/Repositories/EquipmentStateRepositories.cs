using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

public class EquipmentStateRepository : IEquipmentStateRepository
{
    private readonly ProductionDbContext _db;
    public EquipmentStateRepository(ProductionDbContext db) => _db = db;

    public Task<List<EquipmentStateEvent>> GetFromAsync(Guid stationId, DateTimeOffset from, CancellationToken ct = default)
        => _db.EquipmentStateEvents
            .Where(e => e.StationId == stationId && (e.EndedAtUtc == null || e.EndedAtUtc > from))
            .OrderBy(e => e.StartedAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<EquipmentStateEvent>> QueryAsync(Guid? stationId, DateTimeOffset from, DateTimeOffset to, EquipmentState? state,
        bool unassignedOnly, CancellationToken ct = default)
    {
        var unassigned = SystemLossReasons.Unassigned;
        return await _db.EquipmentStateEvents.AsNoTracking()
            .Where(e => (stationId == null || e.StationId == stationId)
                        && e.StartedAtUtc < to && (e.EndedAtUtc == null || e.EndedAtUtc > from)
                        && (state == null || e.State == state)
                        && (!unassignedOnly || e.LossReasonId == unassigned))
            .OrderBy(e => e.StationId).ThenBy(e => e.StartedAtUtc)
            .Take(20_000)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EquipmentStateEvent>> GetOpenAsync(IReadOnlyCollection<Guid>? stationIds, CancellationToken ct = default)
    {
        var ids = stationIds?.ToList();
        return await _db.EquipmentStateEvents.AsNoTracking()
            .Where(e => e.EndedAtUtc == null && (ids == null || ids.Contains(e.StationId)))
            .ToListAsync(ct);
    }

    public Task<EquipmentStateEvent?> GetAsync(Guid id, CancellationToken ct = default)
        => _db.EquipmentStateEvents.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task SaveAsync(IEnumerable<EquipmentStateEvent> added, CancellationToken ct = default)
    {
        _db.EquipmentStateEvents.AddRange(added);
        await _db.SaveChangesAsync(ct);
    }
}

public class ProductionCountRepository : IProductionCountRepository
{
    private readonly ProductionDbContext _db;
    public ProductionCountRepository(ProductionDbContext db) => _db = db;

    /// <summary>
    /// Transaction tự mở phải chạy trong execution strategy: DbContext bật EnableRetryOnFailure, gọi thẳng
    /// BeginTransaction ném InvalidOperationException và mọi bản tin sản lượng từ Edge bị bỏ.
    /// </summary>
    public Task<bool> AddAsync(Guid stationId, DateTimeOffset bucketStartUtc, decimal totalDelta, decimal rejectDelta,
        ProductionCountSource source, Guid? productionOrderId, Guid? messageId, CancellationToken ct = default)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();   // lần thử lại bắt đầu từ trạng thái sạch
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            if (messageId is { } mid)
            {
                if (await _db.ProcessedMessages.AnyAsync(m => m.MessageId == mid, ct)) return false;
                _db.ProcessedMessages.Add(new ProcessedMessage { MessageId = mid, ProcessedAtUtc = DateTimeOffset.UtcNow });
            }

            var row = await _db.ProductionCounts.FirstOrDefaultAsync(c => c.StationId == stationId && c.BucketStartUtc == bucketStartUtc && c.Source == source, ct);
            if (row is null)
            {
                _db.ProductionCounts.Add(new ProductionCount
                {
                    Id = Guid.NewGuid(), StationId = stationId, BucketStartUtc = bucketStartUtc, TotalQty = totalDelta,
                    RejectQty = rejectDelta, Source = source, ProductionOrderId = productionOrderId
                });
            }
            else
            {
                row.TotalQty += totalDelta;
                row.RejectQty += rejectDelta;
                row.ProductionOrderId ??= productionOrderId;
            }
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        });

    public async Task<IReadOnlyList<ProductionCount>> QueryAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
        => await _db.ProductionCounts.AsNoTracking()
            .Where(c => c.StationId == stationId && c.BucketStartUtc >= from && c.BucketStartUtc < to)
            .OrderBy(c => c.BucketStartUtc)
            .ToListAsync(ct);
}

/// <summary>WO đang chạy: schedule slot của máy phủ thời điểm và WO ở trạng thái InProgress.</summary>
public class RunningOrderResolver : IRunningOrderResolver
{
    private readonly ProductionDbContext _db;
    public RunningOrderResolver(ProductionDbContext db) => _db = db;

    public async Task<Guid?> ResolveAsync(Guid stationId, DateTimeOffset at, CancellationToken ct = default)
    {
        const int inProgress = (int)ProductionOrderStatus.InProgress;
        return await (from s in _db.ScheduleSlots.AsNoTracking()
                      join o in _db.ProductionOrders.AsNoTracking() on s.ProductionOrderId equals o.Id
                      where s.StationId == stationId && s.StartUtc <= at && s.EndUtc > at && o.Status == inProgress
                      orderby s.StartUtc descending
                      select (Guid?)o.Id).FirstOrDefaultAsync(ct);
    }
}
