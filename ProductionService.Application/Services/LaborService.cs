using ProductionService.Application.DTOs;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;

namespace ProductionService.Application.Services;

/// <summary>
/// Labor Management (MESA-11): ghi giờ công theo người × lệnh sản xuất × công đoạn.
/// Mỗi người chỉ có một bản ghi đang mở; chỉ ghi cho lệnh đã phát hành và chưa kết thúc.
/// </summary>
public class LaborService
{
    private static readonly ProductionOrderStatus[] Runnable =
    {
        ProductionOrderStatus.Released, ProductionOrderStatus.Dispatched, ProductionOrderStatus.InProgress
    };

    private readonly ILaborEntryRepository _repository;
    private readonly IProductionOrderRepository _orders;
    private readonly TimeProvider _clock;

    public LaborService(ILaborEntryRepository repository, IProductionOrderRepository orders, TimeProvider? clock = null)
    {
        _repository = repository;
        _orders = orders;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<LaborEntryDto> ClockInAsync(ClockInRequestDto request, string actorUserId, bool canManage, CancellationToken ct = default)
    {
        var userId = string.IsNullOrWhiteSpace(request.UserId) ? actorUserId : request.UserId.Trim();
        if (userId != actorUserId && !canManage)
            throw new ProductionRuleException(LaborErrorCodes.NotOwner, "Chỉ Labor.Manage được ghi giờ công thay người khác.", 403);

        var order = await _orders.GetByIdAsync(request.ProductionOrderId, ct)
                    ?? throw new KeyNotFoundException($"Production order {request.ProductionOrderId} not found.");
        if (!Runnable.Contains(order.Status))
            throw new ProductionRuleException(LaborErrorCodes.OrderNotRunnable, $"Lệnh {order.OrderNo} đang {order.Status}, không ghi giờ công được.");
        if (await _repository.GetOpenByUserAsync(userId, ct) is { } open)
            throw new ProductionRuleException(LaborErrorCodes.AlreadyOpen, $"Người dùng đang ghi giờ công mở từ {open.StartUtc:u}; hãy kết thúc trước.", 409);

        var entry = new LaborEntry
        {
            Id = Guid.NewGuid(),
            ProductionOrderId = order.Id,
            OperationId = Guid.TryParse(request.OperationId, out var op) ? op : null,
            StationId = Guid.TryParse(request.StationId, out var st) ? st : null,
            UserId = userId,
            EmployeeCode = string.IsNullOrWhiteSpace(request.EmployeeCode) ? null : request.EmployeeCode.Trim(),
            StartUtc = _clock.GetUtcNow(),
            Note = request.Note,
            CreatedByUserId = actorUserId,
            CreatedAtUtc = _clock.GetUtcNow()
        };
        await _repository.CreateAsync(entry, ct);
        return Map(entry, order.OrderNo);
    }

    public async Task<LaborEntryDto?> ClockOutAsync(Guid id, ClockOutRequestDto request, string actorUserId, bool canManage, CancellationToken ct = default)
    {
        var entry = await _repository.GetByIdAsync(id, ct);
        if (entry is null) return null;
        if (entry.UserId != actorUserId && !canManage)
            throw new ProductionRuleException(LaborErrorCodes.NotOwner, "Chỉ người ghi hoặc Labor.Manage được kết thúc giờ công.", 403);
        if (!entry.IsOpen)
            throw new ProductionRuleException(LaborErrorCodes.AlreadyClosed, "Giờ công đã kết thúc.", 409);

        entry.EndUtc = _clock.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(request.Note)) entry.Note = request.Note.Trim();
        await _repository.UpdateAsync(entry, ct);
        return Map(entry, null);
    }

    public async Task<LaborEntryDto?> GetOpenAsync(string userId, CancellationToken ct = default)
    {
        var entry = await _repository.GetOpenByUserAsync(userId, ct);
        return entry is null ? null : Map(entry, null);
    }

    public async Task<IReadOnlyList<LaborEntryDto>> QueryAsync(string? productionOrderId, string? userId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken ct = default)
    {
        if (fromUtc.HasValue && toUtc.HasValue && toUtc <= fromUtc)
            throw new ProductionRuleException(LaborErrorCodes.InvalidRange, "to phải sau from.", 400);
        Guid? orderId = Guid.TryParse(productionOrderId, out var o) ? o : null;
        var entries = await _repository.QueryAsync(orderId, string.IsNullOrWhiteSpace(userId) ? null : userId.Trim(), fromUtc, toUtc, ct);
        return entries.Select(e => Map(e, null)).ToList();
    }

    /// <summary>Tổng giờ công theo người và theo lệnh trong [from, to) — phần giao của từng bản ghi với khoảng.</summary>
    public async Task<LaborSummaryDto> SummaryAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        if (toUtc <= fromUtc)
            throw new ProductionRuleException(LaborErrorCodes.InvalidRange, "to phải sau from.", 400);
        var now = _clock.GetUtcNow();
        var entries = await _repository.QueryAsync(null, null, fromUtc, toUtc, ct);
        var clipped = entries.Select(e => (Entry: e, Hours: ClippedHours(e, fromUtc, toUtc, now))).Where(x => x.Hours > 0).ToList();

        var orderNos = new Dictionary<Guid, string?>();
        foreach (var id in clipped.Select(x => x.Entry.ProductionOrderId).Distinct())
            orderNos[id] = (await _orders.GetByIdAsync(id.ToString("D"), ct))?.OrderNo;

        return new LaborSummaryDto
        {
            FromUtc = fromUtc,
            ToUtc = toUtc,
            TotalHours = Math.Round(clipped.Sum(x => x.Hours), 2),
            ByUser = clipped.GroupBy(x => x.Entry.UserId)
                .Select(g => new LaborSummaryRowDto
                {
                    Key = g.Key,
                    Label = g.Select(x => x.Entry.EmployeeCode).FirstOrDefault(c => c is not null),
                    Hours = Math.Round(g.Sum(x => x.Hours), 2),
                    Entries = g.Count()
                })
                .OrderByDescending(r => r.Hours).ToList(),
            ByOrder = clipped.GroupBy(x => x.Entry.ProductionOrderId)
                .Select(g => new LaborSummaryRowDto
                {
                    Key = g.Key.ToString("D"),
                    Label = orderNos[g.Key],
                    Hours = Math.Round(g.Sum(x => x.Hours), 2),
                    Entries = g.Count()
                })
                .OrderByDescending(r => r.Hours).ToList()
        };
    }

    private static double ClippedHours(LaborEntry e, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        var start = e.StartUtc > from ? e.StartUtc : from;
        var end = e.EndUtc ?? now;
        if (end > to) end = to;
        return end > start ? (end - start).TotalHours : 0;
    }

    private LaborEntryDto Map(LaborEntry e, string? orderNo) => new()
    {
        Id = e.Id.ToString("D"),
        ProductionOrderId = e.ProductionOrderId.ToString("D"),
        OrderNo = orderNo,
        OperationId = e.OperationId?.ToString("D"),
        StationId = e.StationId?.ToString("D"),
        UserId = e.UserId,
        EmployeeCode = e.EmployeeCode,
        StartUtc = e.StartUtc,
        EndUtc = e.EndUtc,
        IsOpen = e.IsOpen,
        Minutes = Math.Round(e.Minutes(_clock.GetUtcNow()), 1),
        Note = e.Note
    };
}
