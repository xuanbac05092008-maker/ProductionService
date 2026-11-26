using ProductionService.Application.DTOs;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

/// <summary>
/// Tích hợp ERP theo ISA-95 Part 5 / B2MML (không phụ thuộc sản phẩm ERP cụ thể):
///   - Nhận <c>ProductionSchedule</c>: mỗi ProductionRequest → lệnh sản xuất Planned, số lệnh = ID của ERP (idempotent:
///     gửi lại cùng ID thì cập nhật lệnh còn Planned, lệnh đã phát hành thì bỏ qua).
///   - Gửi <c>ProductionPerformance</c>: sản lượng tốt/phế/làm lại của lệnh Completed/Closed trong khoảng thời gian.
/// Bộ chuyển đổi (adapter) riêng cho từng ERP chỉ cần ánh xạ sang/từ hai tài liệu này.
/// </summary>
public class ErpIntegrationService
{
    private readonly IProductionOrderRepository _orders;
    private readonly IPartDirectory _parts;
    private readonly TimeProvider _clock;

    public ErpIntegrationService(IProductionOrderRepository orders, IPartDirectory parts, TimeProvider? clock = null)
    {
        _orders = orders;
        _parts = parts;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ErpImportResultDto> ImportProductionScheduleAsync(string xml, string? userId, CancellationToken ct = default)
    {
        var parseErrors = new List<string>();
        var requests = B2mmlMapper.ParseProductionSchedule(xml, parseErrors);
        var result = new ErpImportResultDto();
        foreach (var error in parseErrors)
            Add(result, new ErpImportLineDto { RequestId = error.Split(':')[0], Action = "Error", Message = error });

        foreach (var request in requests)
        {
            var partId = await _parts.ResolvePartIdAsync(request.MaterialCode, ct);
            if (partId is null)
            {
                Add(result, new ErpImportLineDto { RequestId = request.Id, Action = "Error", Message = $"PART_NOT_MAPPED: {request.MaterialCode}" });
                continue;
            }

            var priority = request.Priority ?? WorkOrderRules.DefaultPriority;
            try
            {
                WorkOrderRules.ValidatePlanning(priority, request.EarliestStartUtc, request.DueUtc);
            }
            catch (ProductionRuleException ex)
            {
                Add(result, new ErpImportLineDto { RequestId = request.Id, Action = "Error", Message = $"{ex.Code}: {ex.Message}" });
                continue;
            }

            var existing = (await _orders.GetAllAsync(null, null, request.Id, ct))
                .FirstOrDefault(o => string.Equals(o.OrderNo, request.Id, StringComparison.Ordinal));
            if (existing is not null)
            {
                if (existing.Status != ProductionOrderStatus.Planned || existing.PartId != partId)
                {
                    Add(result, new ErpImportLineDto
                    {
                        RequestId = request.Id, Action = "Skipped", ProductionOrderId = existing.Id.ToString("D"),
                        Message = existing.PartId != partId ? "PART_CHANGED" : $"ORDER_{existing.Status.ToString().ToUpperInvariant()}"
                    });
                    continue;
                }
                existing.Quantity = request.Quantity;
                existing.Unit = request.Unit ?? existing.Unit;
                existing.DueDateUtc = request.DueUtc;
                existing.PlannedStartUtc = request.EarliestStartUtc;
                existing.Priority = priority;
                existing.Note = request.Description ?? existing.Note;
                await _orders.UpdateAsync(existing, ct);
                Add(result, new ErpImportLineDto { RequestId = request.Id, Action = "Updated", ProductionOrderId = existing.Id.ToString("D") });
                continue;
            }

            var order = new ProductionOrder
            {
                OrderNo = request.Id,
                PartId = partId.Value,
                Quantity = request.Quantity,
                Unit = request.Unit,
                DueDateUtc = request.DueUtc,
                PlannedStartUtc = request.EarliestStartUtc,
                Priority = priority,
                Note = request.Description ?? "ERP B2MML ProductionSchedule",
                CreatedByUserId = userId ?? "erp"
            };
            await _orders.CreateAsync(order, ct);
            Add(result, new ErpImportLineDto { RequestId = request.Id, Action = "Created", ProductionOrderId = order.Id.ToString("D") });
        }
        return result;
    }

    /// <summary>B2MML ProductionPerformance của lệnh hoàn thành (CompletedAtUtc trong [from, to)).</summary>
    public async Task<string> ExportProductionPerformanceAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        if (toUtc <= fromUtc)
            throw new ProductionRuleException("ERP_INVALID_RANGE", "to phải sau from.", 400);
        var orders = new List<ProductionOrder>();
        foreach (var status in new[] { ProductionOrderStatus.Completed, ProductionOrderStatus.Closed })
            orders.AddRange(await _orders.GetAllAsync(status, null, null, ct));

        var inRange = orders
            .Where(o => o.CompletedAtUtc is { } c && c >= fromUtc && c < toUtc)
            .OrderBy(o => o.CompletedAtUtc);
        var now = _clock.GetUtcNow();
        return B2mmlMapper.BuildProductionPerformance(inRange, now, $"PP-{now:yyyyMMddHHmmss}");
    }

    private static void Add(ErpImportResultDto result, ErpImportLineDto line)
    {
        result.Lines.Add(line);
        switch (line.Action)
        {
            case "Created": result.Created++; break;
            case "Updated": result.Updated++; break;
            case "Skipped": result.Skipped++; break;
            default: result.Errors++; break;
        }
    }
}
