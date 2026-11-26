using System.Text.Json;
using Microsoft.Extensions.Logging;
using ProductionService.Application.DTOs;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

/// <summary>
/// Work order: CRUD + vòng đời, và thực thi R14 (Hold/Resume, công đoạn, báo cáo sản lượng — PR1–PR9).
/// Chuyển trạng thái sai ném <see cref="ProductionRuleException"/> (422 <c>{ code, message }</c>); không tìm thấy trả null (404).
/// </summary>
public class WorkOrderService
{
    public const string ReportEndpoint = "PR7";

    private readonly IProductionOrderRepository _repository;
    private readonly IWorkOrderExecutionRepository _execution;
    private readonly IRoutingClient _routing;
    private readonly TimeProvider _time;
    private readonly ILogger<WorkOrderService> _logger;

    public WorkOrderService(IProductionOrderRepository repository, IWorkOrderExecutionRepository execution, IRoutingClient routing,
        TimeProvider time, ILogger<WorkOrderService> logger)
    {
        _repository = repository;
        _execution = execution;
        _routing = routing;
        _time = time;
        _logger = logger;
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    public async Task<IReadOnlyList<ProductionOrderDto>> GetAllAsync(string? status, string? partId, string? search,
        Guid? stationId = null, int? priority = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default)
    {
        ProductionOrderStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ProductionOrderStatus>(status, true, out var s))
            statusFilter = s;

        var filter = new WorkOrderFilter(statusFilter, Guid.TryParse(partId, out var p) ? p : null, search, stationId, priority, from, to);
        return (await _execution.QueryAsync(filter, ct)).Select(Map).ToList();
    }

    public async Task<ProductionOrderDto?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var model = await _repository.GetByIdAsync(id, ct);
        return model is null ? null : Map(model);
    }

    public async Task<ProductionOrderDto?> CreateAsync(CreateProductionOrderRequestDto request, string? userId = null, CancellationToken ct = default)
    {
        if (!Guid.TryParse(request.PartId, out var partId) || request.Quantity <= 0) return null;
        var priority = request.Priority ?? WorkOrderRules.DefaultPriority;
        WorkOrderRules.ValidatePlanning(priority, request.PlannedStartUtc, request.DueDateUtc);

        var seq = await _repository.CountCreatedTodayAsync(ct) + 1;
        var model = new ProductionOrder
        {
            OrderNo = $"WO-{DateTimeOffset.UtcNow:yyyyMMdd}-{seq:D4}",
            PartId = partId,
            Quantity = request.Quantity,
            Unit = request.Unit,
            DueDateUtc = request.DueDateUtc,
            RoutingId = Guid.TryParse(request.RoutingId, out var r) ? r : null,
            BomId = Guid.TryParse(request.BomId, out var b) ? b : null,
            Note = request.Note,
            Priority = priority,
            PlannedStartUtc = request.PlannedStartUtc,
            CreatedByUserId = userId
        };

        await _repository.CreateAsync(model, ct);
        return Map(model);
    }

    public async Task<ProductionOrderDto?> UpdateAsync(string id, UpdateProductionOrderRequestDto request, CancellationToken ct = default)
    {
        var current = await _repository.GetByIdAsync(id, ct);
        if (current is null || current.Status != ProductionOrderStatus.Planned) return null; // chỉ sửa khi Planned
        if (request.Quantity <= 0) return null;
        var priority = request.Priority ?? current.Priority;
        WorkOrderRules.ValidatePlanning(priority, request.PlannedStartUtc, request.DueDateUtc);

        current.Quantity = request.Quantity;
        current.Unit = request.Unit;
        current.DueDateUtc = request.DueDateUtc;
        current.RoutingId = Guid.TryParse(request.RoutingId, out var r) ? r : null;
        current.BomId = Guid.TryParse(request.BomId, out var b) ? b : null;
        current.Note = request.Note;
        current.Priority = priority;
        current.PlannedStartUtc = request.PlannedStartUtc;

        var ok = await _repository.UpdateAsync(current, ct);
        return ok ? await GetByIdAsync(id, ct) : null;
    }

    public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => _repository.DeleteAsync(id, ct);

    /// <summary>Quy tắc 13: release snapshot routing thành công đoạn.</summary>
    public async Task<ProductionOrderDto?> ReleaseAsync(string id, string? userId = null, CancellationToken ct = default)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        if (order is null) return null;
        WorkOrderRules.Transition(order, ProductionOrderStatus.Released, Now, userId);

        List<ProductionOrderOperation>? operations = null;
        if (order.RoutingId is { } routingId)
        {
            if (!_routing.IsConfigured)
                _logger.LogWarning("ConfigService:BaseUrl chưa cấu hình — release {OrderNo} không tạo công đoạn", order.OrderNo);
            else if ((await _execution.GetOperationsAsync(order.Id, ct)).Count == 0)
            {
                var steps = await _routing.GetStepsAsync(routingId, ct)
                            ?? throw new ProductionRuleException(WorkOrderErrorCodes.RoutingNotFound, $"Không tìm thấy routing {routingId}.");
                operations = WorkOrderRules.BuildOperations(order, steps, Now);
            }
        }

        await _execution.SaveAsync(order, operations, ct: ct);
        return Map(order);
    }

    public async Task<ProductionOrderDto?> ApplyApprovalStatusAsync(string id, string? statusCode, CancellationToken ct = default)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        if (order is null) return null;
        if (!string.Equals(statusCode, "Completed", StringComparison.OrdinalIgnoreCase)) return Map(order);
        if (order.Status != ProductionOrderStatus.Planned) return Map(order);
        return await ReleaseAsync(id, "workflow", ct);
    }

    public Task<ProductionOrderDto?> DispatchAsync(string id, CancellationToken ct = default)
        => TransitionAsync(id, ProductionOrderStatus.Dispatched, ct);

    /// <summary>Quy tắc 14: start lần đầu set ActualStartUtc.</summary>
    public Task<ProductionOrderDto?> StartAsync(string id, CancellationToken ct = default)
        => TransitionAsync(id, ProductionOrderStatus.InProgress, ct);

    /// <summary>
    /// Hoàn thành lệnh: mọi công đoạn Completed, hoặc <paramref name="force"/> (quyền WorkOrders.Manage, kiểm ở controller).
    /// TODO(R48): backflush tự động theo BOM + nhập kho thành phẩm.
    /// </summary>
    public async Task<ProductionOrderDto?> CompleteAsync(string id, bool force = false, CancellationToken ct = default)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        if (order is null) return null;
        WorkOrderRules.Complete(order, await _execution.GetOperationsAsync(order.Id, ct), force, Now);
        await _execution.SaveAsync(order, ct: ct);
        return Map(order);
    }

    public Task<ProductionOrderDto?> CloseAsync(string id, CancellationToken ct = default)
        => TransitionAsync(id, ProductionOrderStatus.Closed, ct);

    public Task<ProductionOrderDto?> CancelAsync(string id, CancellationToken ct = default)
        => TransitionAsync(id, ProductionOrderStatus.Cancelled, ct);

    /// <summary>PR3.</summary>
    public Task<ProductionOrderDto?> HoldAsync(string id, string? reason, CancellationToken ct = default)
        => MutateAsync(id, o => WorkOrderRules.Hold(o, reason, Now), ct);

    /// <summary>PR4 — trả về trạng thái trước Hold.</summary>
    public Task<ProductionOrderDto?> ResumeAsync(string id, CancellationToken ct = default)
        => MutateAsync(id, o => WorkOrderRules.Resume(o, Now), ct);

    // ── Công đoạn (PR5, PR6) ──
    public async Task<IReadOnlyList<OperationDto>?> GetOperationsAsync(string id, CancellationToken ct = default)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        return order is null ? null : (await _execution.GetOperationsAsync(order.Id, ct)).Select(Map).ToList();
    }

    public enum OperationAction { Start, Pause, Complete }

    public async Task<OperationDto?> ChangeOperationAsync(string id, Guid operationId, OperationAction action, CancellationToken ct = default)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        if (order is null) return null;
        var operations = await _execution.GetOperationsAsync(order.Id, ct);
        var op = operations.FirstOrDefault(o => o.Id == operationId);
        if (op is null) return null;

        switch (action)
        {
            case OperationAction.Start: WorkOrderRules.StartOperation(order, operations, op, Now); break;
            case OperationAction.Pause: WorkOrderRules.PauseOperation(order, op, Now); break;
            default: WorkOrderRules.CompleteOperation(order, op, Now); break;
        }

        await _execution.SaveAsync(order, new[] { op }, ct: ct);
        return Map(op);
    }

    // ── Báo cáo sản lượng (PR7–PR9) ──
    /// <summary>PR7 — cập nhật số lượng WO + công đoạn cùng transaction; <paramref name="idempotencyKey"/> trong 24 giờ trả lại kết quả lần đầu.</summary>
    public async Task<ProductionReportDto?> ReportAsync(string id, CreateProductionReportRequest request, string userId, Guid? idempotencyKey,
        CancellationToken ct = default)
    {
        if (idempotencyKey is { } key
            && await _execution.FindIdempotencyAsync(key, ReportEndpoint, Now - WorkOrderRules.VoidWindow, ct) is { } cached)
            return JsonSerializer.Deserialize<ProductionReportDto>(cached.ResponseJson);

        var order = await _repository.GetByIdAsync(id, ct);
        if (order is null) return null;
        var operations = await _execution.GetOperationsAsync(order.Id, ct);
        ProductionOrderOperation? op = null;
        if (request.OperationId is { } opId)
            op = operations.FirstOrDefault(o => o.Id == opId) ?? throw new KeyNotFoundException($"Operation {opId} not found.");

        var input = new ReportInput(request.OperationId, request.StationId, request.ShiftConfigId, request.ShiftDate,
            request.GoodQty, request.ScrapQty, request.ReworkQty, request.LotId,
            request.Defects?.Select(d => new ReportDefectInput(d.DefectCodeId, d.Qty)).ToList(), request.Note);
        var report = WorkOrderRules.Report(order, operations, op, input, userId, Now);
        var dto = Map(report);

        var idempotency = idempotencyKey is { } k
            ? new IdempotencyRecord { Key = k, Endpoint = ReportEndpoint, ResponseJson = JsonSerializer.Serialize(dto), CreatedAtUtc = Now }
            : null;
        await _execution.SaveAsync(order, op is null ? null : new[] { op }, newReport: report, idempotency: idempotency, ct: ct);
        return dto;
    }

    public async Task<IReadOnlyList<ProductionReportDto>?> GetReportsAsync(string id, CancellationToken ct = default)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        return order is null ? null : (await _execution.GetReportsAsync(order.Id, ct)).Select(Map).ToList();
    }

    /// <summary>PR9 — trả false khi không tìm thấy.</summary>
    public async Task<bool> VoidReportAsync(Guid reportId, string? reason, string? userId, bool isManager, CancellationToken ct = default)
    {
        var report = await _execution.GetReportAsync(reportId, ct);
        if (report is null) return false;
        var order = await _repository.GetByIdAsync(report.ProductionOrderId.ToString("D"), ct)
                    ?? throw new KeyNotFoundException($"Work order {report.ProductionOrderId} not found.");
        var operations = await _execution.GetOperationsAsync(order.Id, ct);

        WorkOrderRules.Void(report, order, operations, reason, userId, isManager, Now);
        var op = report.OperationId is { } opId ? operations.Where(o => o.Id == opId).ToList() : null;
        await _execution.SaveAsync(order, op, voidedReport: report, ct: ct);
        return true;
    }

    private Task<ProductionOrderDto?> TransitionAsync(string id, ProductionOrderStatus next, CancellationToken ct)
        => MutateAsync(id, o => WorkOrderRules.Transition(o, next, Now), ct);

    private async Task<ProductionOrderDto?> MutateAsync(string id, Action<ProductionOrder> change, CancellationToken ct)
    {
        var order = await _repository.GetByIdAsync(id, ct);
        if (order is null) return null;
        change(order);
        await _execution.SaveAsync(order, ct: ct);
        return Map(order);
    }

    private static ProductionOrderDto Map(ProductionOrder m) => new()
    {
        Id = m.Id.ToString("D"),
        OrderNo = m.OrderNo,
        PartId = m.PartId.ToString("D"),
        Quantity = m.Quantity,
        Unit = m.Unit,
        DueDateUtc = m.DueDateUtc,
        Status = m.Status.ToString(),
        RoutingId = m.RoutingId?.ToString("D"),
        BomId = m.BomId?.ToString("D"),
        MrpSuggestionId = m.MrpSuggestionId?.ToString("D"),
        Note = m.Note,
        ReleasedAtUtc = m.ReleasedAtUtc,
        CompletedAtUtc = m.CompletedAtUtc,
        CreatedAtUtc = m.CreatedAtUtc,
        UpdatedAtUtc = m.UpdatedAtUtc,
        Priority = m.Priority,
        PlannedStartUtc = m.PlannedStartUtc,
        ActualStartUtc = m.ActualStartUtc,
        GoodQty = m.GoodQty,
        ScrapQty = m.ScrapQty,
        ReworkQty = m.ReworkQty,
        ProgressPct = WorkOrderRules.ProgressPct(m),
        HoldReason = m.HoldReason,
        HeldAtUtc = m.HeldAtUtc,
        CreatedByUserId = m.CreatedByUserId,
        ReleasedByUserId = m.ReleasedByUserId
    };

    private static OperationDto Map(ProductionOrderOperation o) => new(o.Id, o.StepNo, o.OperationId, o.StationId, o.PlannedQty,
        o.GoodQty, o.ScrapQty, o.ReworkQty, o.Status.ToString(), o.ActualStartUtc, o.ActualEndUtc);

    private static ProductionReportDto Map(ProductionReport r) => new(r.Id, r.ProductionOrderId, r.OperationId, r.StationId, r.ShiftConfigId,
        r.ShiftDate, r.GoodQty, r.ScrapQty, r.ReworkQty, r.LotId, r.Source.ToString(), r.ReportedAtUtc, r.ReportedByUserId,
        r.IsVoided, r.VoidReason, r.Note, r.Defects.Select(d => new ReportDefectDto(d.DefectCodeId, d.Qty)).ToList());
}
