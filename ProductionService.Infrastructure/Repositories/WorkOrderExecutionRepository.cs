using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>R14 — thực thi WO. Mỗi thao tác ghi gọi đúng một <c>SaveChanges</c> (một transaction).</summary>
public class WorkOrderExecutionRepository : IWorkOrderExecutionRepository
{
    private readonly ProductionDbContext _db;

    public WorkOrderExecutionRepository(ProductionDbContext db) => _db = db;

    public async Task<IReadOnlyList<ProductionOrder>> QueryAsync(WorkOrderFilter f, CancellationToken ct = default)
    {
        var q = _db.ProductionOrders.AsNoTracking().AsQueryable();
        if (f.Status.HasValue) q = q.Where(x => x.Status == (int)f.Status.Value);
        if (f.PartId.HasValue) q = q.Where(x => x.PartId == f.PartId.Value);
        if (f.Priority.HasValue) q = q.Where(x => x.Priority == f.Priority.Value);
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var kw = f.Search.Trim().ToLower();
            q = q.Where(x => x.OrderNo.ToLower().Contains(kw));
        }
        if (f.StationId.HasValue)
        {
            var station = f.StationId.Value;
            q = q.Where(x => _db.ProductionOrderOperations.Any(o => o.ProductionOrderId == x.Id && o.StationId == station)
                             || _db.ScheduleSlots.Any(s => s.ProductionOrderId == x.Id && s.StationId == station));
        }
        // Khoảng thời gian theo ngày bắt đầu kế hoạch, thiếu thì theo hạn giao
        if (f.From.HasValue) q = q.Where(x => (x.PlannedStartUtc ?? x.DueDateUtc) >= f.From.Value);
        if (f.To.HasValue) q = q.Where(x => (x.PlannedStartUtc ?? x.DueDateUtc) < f.To.Value);

        var list = await q.OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
        return list.Select(ProductionOrderRepository.Map).ToList();
    }

    public async Task<IReadOnlyList<ProductionOrderOperation>> GetOperationsAsync(Guid orderId, CancellationToken ct = default)
        => await _db.ProductionOrderOperations.AsNoTracking()
            .Where(o => o.ProductionOrderId == orderId).OrderBy(o => o.StepNo).ToListAsync(ct);

    public async Task<IReadOnlyList<ProductionReport>> GetReportsAsync(Guid orderId, CancellationToken ct = default)
        => await _db.ProductionReports.AsNoTracking().Include(r => r.Defects)
            .Where(r => r.ProductionOrderId == orderId).OrderByDescending(r => r.ReportedAtUtc).ToListAsync(ct);

    public Task<ProductionReport?> GetReportAsync(Guid reportId, CancellationToken ct = default)
        => _db.ProductionReports.AsNoTracking().Include(r => r.Defects).FirstOrDefaultAsync(r => r.Id == reportId, ct);

    public async Task<IReadOnlyList<ProductionReport>> GetStationReportsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
        => await _db.ProductionReports.AsNoTracking()
            .Where(r => r.StationId == stationId && !r.IsVoided && r.ReportedAtUtc >= from && r.ReportedAtUtc < to).ToListAsync(ct);

    public async Task SaveAsync(ProductionOrder order, IEnumerable<ProductionOrderOperation>? operations = null,
        ProductionReport? newReport = null, ProductionReport? voidedReport = null, IdempotencyRecord? idempotency = null,
        CancellationToken ct = default)
    {
        var entity = await _db.ProductionOrders.FirstOrDefaultAsync(x => x.Id == order.Id, ct)
                     ?? throw new KeyNotFoundException($"Work order {order.Id} not found.");
        ProductionOrderRepository.CopyExecutionState(order, entity);

        if (operations is not null)
        {
            var ops = operations.ToList();
            var ids = ops.Select(o => o.Id).ToList();
            var existing = await _db.ProductionOrderOperations.Where(o => ids.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
            foreach (var op in ops)
            {
                if (existing.TryGetValue(op.Id, out var tracked)) _db.Entry(tracked).CurrentValues.SetValues(op);
                else _db.ProductionOrderOperations.Add(op);
            }
        }

        if (newReport is not null) _db.ProductionReports.Add(newReport);

        if (voidedReport is not null)
        {
            var tracked = await _db.ProductionReports.FirstAsync(r => r.Id == voidedReport.Id, ct);
            tracked.IsVoided = voidedReport.IsVoided;
            tracked.VoidReason = voidedReport.VoidReason;
        }

        if (idempotency is not null) await StageIdempotencyAsync(idempotency, ct);

        await _db.SaveChangesAsync(ct);
    }

    public async Task SaveIdempotencyAsync(IdempotencyRecord record, CancellationToken ct = default)
    {
        await StageIdempotencyAsync(record, ct);
        await _db.SaveChangesAsync(ct);
    }

    private async Task StageIdempotencyAsync(IdempotencyRecord record, CancellationToken ct)
    {
        // Dọn khóa quá 24 giờ (kể cả khóa cùng giá trị đã hết hạn)
        var cutoff = record.CreatedAtUtc.AddHours(-24);
        await _db.IdempotencyKeys.Where(k => k.CreatedAtUtc < cutoff || k.Key == record.Key).ExecuteDeleteAsync(ct);
        _db.IdempotencyKeys.Add(record);
    }

    public Task<IdempotencyRecord?> FindIdempotencyAsync(Guid key, string endpoint, DateTimeOffset notBeforeUtc, CancellationToken ct = default)
        => _db.IdempotencyKeys.AsNoTracking()
            .FirstOrDefaultAsync(k => k.Key == key && k.Endpoint == endpoint && k.CreatedAtUtc >= notBeforeUtc, ct);
}
