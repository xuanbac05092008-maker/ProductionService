using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

public static class WorkOrderErrorCodes
{
    public const string InvalidPriority = "INVALID_PRIORITY";
    public const string PlannedStartAfterDue = "PLANNED_START_AFTER_DUE";
    public const string InvalidTransition = "INVALID_TRANSITION";
    public const string ReasonRequired = "REASON_REQUIRED";
    public const string NotHeld = "NOT_HELD";
    public const string WoNotInProgress = "WO_NOT_IN_PROGRESS";
    public const string PreviousStepNotStarted = "PREVIOUS_STEP_NOT_STARTED";
    public const string OperationsNotCompleted = "OPERATIONS_NOT_COMPLETED";
    public const string ZeroQuantity = "ZERO_QUANTITY";
    public const string InvalidQuantity = "INVALID_QUANTITY";
    public const string DefectQtyExceeds = "DEFECT_QTY_EXCEEDS";
    public const string WoNotActive = "WO_NOT_ACTIVE";
    public const string StationRequired = "STATION_REQUIRED";
    public const string VoidWindowExpired = "VOID_WINDOW_EXPIRED";
    public const string AlreadyVoided = "ALREADY_VOIDED";
    public const string NotReportOwner = "NOT_REPORT_OWNER";
    public const string RoutingNotFound = "ROUTING_NOT_FOUND";
}

/// <summary>Bước routing đọc từ ConfigService (<c>GET api/Routings/{id}</c>).</summary>
/// <summary>Bước routing từ ConfigService; setup/cycle/yield dùng cho lập lịch năng lực (R44).</summary>
public sealed record RoutingStepInfo(Guid Id, int StepNo, Guid OperationId, Guid? StationId,
    decimal SetupTimeMinutes = 0, decimal CycleTimeSeconds = 0, decimal YieldPercent = 100);

public sealed record ReportDefectInput(Guid DefectCodeId, decimal Qty);

public sealed record ReportInput(Guid? OperationId, Guid? StationId, Guid? ShiftConfigId, DateOnly? ShiftDate,
    decimal GoodQty, decimal ScrapQty, decimal ReworkQty, Guid? LotId, IReadOnlyList<ReportDefectInput>? Defects, string? Note);

/// <summary>
/// Quy tắc work order R14 (module-productionservice.md §5 quy tắc 13–15, §4.1 PR1–PR9). Hàm thuần, ném
/// <see cref="ProductionRuleException"/> có mã.
/// <para>Sản lượng: phế/làm lại của WO = Σ mọi báo cáo; <b>tốt</b> của WO chỉ tính báo cáo cấp WO hoặc của công đoạn cuối
/// (tránh cộng trùng hàng tốt qua nhiều công đoạn).</para>
/// </summary>
public static class WorkOrderRules
{
    public const int DefaultPriority = 3;
    public static readonly TimeSpan VoidWindow = TimeSpan.FromHours(24);

    public static void ValidatePlanning(int priority, DateTimeOffset? plannedStartUtc, DateTimeOffset? dueDateUtc)
    {
        if (priority is < 1 or > 5)
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidPriority, "Priority phải từ 1 (cao nhất) đến 5.");
        if (plannedStartUtc is { } start && dueDateUtc is { } due && start > due)
            throw new ProductionRuleException(WorkOrderErrorCodes.PlannedStartAfterDue, "Ngày bắt đầu kế hoạch sau hạn giao.");
    }

    public static void Transition(ProductionOrder order, ProductionOrderStatus next, DateTimeOffset now, string? userId = null)
    {
        if (!order.CanTransitionTo(next))
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidTransition, $"Không chuyển được từ {order.Status} sang {next}.");

        order.Status = next;
        switch (next)
        {
            case ProductionOrderStatus.Released:
                order.ReleasedAtUtc = now;
                order.ReleasedByUserId = userId;
                break;
            case ProductionOrderStatus.InProgress:
                order.ActualStartUtc ??= now;
                break;
            case ProductionOrderStatus.Completed:
                order.CompletedAtUtc = now;
                break;
        }
        order.UpdatedAtUtc = now;
    }

    public static void Hold(ProductionOrder order, string? reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ProductionRuleException(WorkOrderErrorCodes.ReasonRequired, "Cần nhập lý do tạm giữ.");
        if (!order.CanTransitionTo(ProductionOrderStatus.Held))
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidTransition, $"Không tạm giữ được lệnh ở trạng thái {order.Status}.");

        order.StatusBeforeHold = order.Status;
        order.Status = ProductionOrderStatus.Held;
        order.HoldReason = reason.Trim().Length > 500 ? reason.Trim()[..500] : reason.Trim();
        order.HeldAtUtc = now;
        order.UpdatedAtUtc = now;
    }

    public static void Resume(ProductionOrder order, DateTimeOffset now)
    {
        if (order.Status != ProductionOrderStatus.Held || order.StatusBeforeHold is null)
            throw new ProductionRuleException(WorkOrderErrorCodes.NotHeld, "Lệnh không ở trạng thái tạm giữ.");

        order.Status = order.StatusBeforeHold.Value;
        order.StatusBeforeHold = null;
        order.HoldReason = null;
        order.HeldAtUtc = null;
        order.UpdatedAtUtc = now;
    }

    /// <summary>Quy tắc 14: complete cần mọi công đoạn Completed, hoặc <paramref name="force"/> (quyền WorkOrders.Manage).</summary>
    public static void Complete(ProductionOrder order, IReadOnlyList<ProductionOrderOperation> operations, bool force, DateTimeOffset now)
    {
        if (!force && operations.Any(o => o.Status != OperationStatus.Completed))
            throw new ProductionRuleException(WorkOrderErrorCodes.OperationsNotCompleted, "Còn công đoạn chưa hoàn thành.");
        Transition(order, ProductionOrderStatus.Completed, now);
    }

    /// <summary>Quy tắc 13: snapshot một cấp routing khi release.</summary>
    public static List<ProductionOrderOperation> BuildOperations(ProductionOrder order, IEnumerable<RoutingStepInfo> steps, DateTimeOffset now)
        => steps.OrderBy(s => s.StepNo).Select(s => new ProductionOrderOperation
        {
            Id = Guid.NewGuid(),
            ProductionOrderId = order.Id,
            RoutingStepId = s.Id,
            StepNo = s.StepNo,
            OperationId = s.OperationId,
            StationId = s.StationId,
            PlannedQty = order.Quantity,
            UpdatedAtUtc = now
        }).ToList();

    // ── Công đoạn (PR6) ──
    public static void StartOperation(ProductionOrder order, IReadOnlyList<ProductionOrderOperation> operations, ProductionOrderOperation op, DateTimeOffset now)
    {
        RequireInProgress(order);
        var previous = operations.Where(o => o.StepNo < op.StepNo).OrderByDescending(o => o.StepNo).FirstOrDefault();
        if (previous is { Status: OperationStatus.Pending })
            throw new ProductionRuleException(WorkOrderErrorCodes.PreviousStepNotStarted, $"Công đoạn {previous.StepNo} chưa bắt đầu.");
        if (op.Status is not (OperationStatus.Pending or OperationStatus.Paused))
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidTransition, $"Công đoạn đang {op.Status}.");

        op.Status = OperationStatus.InProgress;
        op.ActualStartUtc ??= now;
        op.UpdatedAtUtc = now;
    }

    public static void PauseOperation(ProductionOrder order, ProductionOrderOperation op, DateTimeOffset now)
    {
        RequireInProgress(order);
        if (op.Status != OperationStatus.InProgress)
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidTransition, $"Công đoạn đang {op.Status}.");
        op.Status = OperationStatus.Paused;
        op.UpdatedAtUtc = now;
    }

    public static void CompleteOperation(ProductionOrder order, ProductionOrderOperation op, DateTimeOffset now)
    {
        RequireInProgress(order);
        if (op.Status is not (OperationStatus.InProgress or OperationStatus.Paused))
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidTransition, $"Công đoạn đang {op.Status}.");
        op.Status = OperationStatus.Completed;
        op.ActualEndUtc = now;
        op.UpdatedAtUtc = now;
    }

    private static void RequireInProgress(ProductionOrder order)
    {
        if (order.Status != ProductionOrderStatus.InProgress)
            throw new ProductionRuleException(WorkOrderErrorCodes.WoNotInProgress, $"Lệnh đang {order.Status}.");
    }

    // ── Báo cáo sản lượng (PR7, PR9) ──
    /// <summary>Tạo báo cáo và cộng dồn vào WO + công đoạn (quy tắc 15: Held chặn báo cáo).</summary>
    public static ProductionReport Report(ProductionOrder order, IReadOnlyList<ProductionOrderOperation> operations, ProductionOrderOperation? op,
        ReportInput input, string userId, DateTimeOffset now, ProductionReportSource source = ProductionReportSource.Manual)
    {
        if (order.Status != ProductionOrderStatus.InProgress)
            throw new ProductionRuleException(WorkOrderErrorCodes.WoNotActive, $"Lệnh đang {order.Status}, không nhận báo cáo.");
        if (input.GoodQty < 0 || input.ScrapQty < 0 || input.ReworkQty < 0)
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidQuantity, "Số lượng không được âm.");
        if (input.GoodQty + input.ScrapQty + input.ReworkQty == 0)
            throw new ProductionRuleException(WorkOrderErrorCodes.ZeroQuantity, "Tổng số lượng phải lớn hơn 0.");

        var defects = input.Defects ?? Array.Empty<ReportDefectInput>();
        if (defects.Any(d => d.Qty <= 0 || d.DefectCodeId == Guid.Empty))
            throw new ProductionRuleException(WorkOrderErrorCodes.InvalidQuantity, "Mỗi dòng lỗi cần mã lỗi và số lượng > 0.");
        if (defects.Sum(d => d.Qty) > input.ScrapQty + input.ReworkQty)
            throw new ProductionRuleException(WorkOrderErrorCodes.DefectQtyExceeds, "Tổng số lượng lỗi vượt phế + làm lại.");

        var stationId = input.StationId ?? op?.StationId;
        if (stationId is null || stationId == Guid.Empty)
            throw new ProductionRuleException(WorkOrderErrorCodes.StationRequired, "Cần chọn máy.");

        var report = new ProductionReport
        {
            Id = Guid.NewGuid(),
            ProductionOrderId = order.Id,
            OperationId = op?.Id,
            StationId = stationId.Value,
            ShiftConfigId = input.ShiftConfigId,
            ShiftDate = input.ShiftDate,
            GoodQty = input.GoodQty,
            ScrapQty = input.ScrapQty,
            ReworkQty = input.ReworkQty,
            LotId = input.LotId,
            Source = source,
            ReportedAtUtc = now,
            ReportedByUserId = userId,
            Note = input.Note,
            Defects = defects.Select(d => new ProductionReportDefect { Id = Guid.NewGuid(), DefectCodeId = d.DefectCodeId, Qty = d.Qty }).ToList()
        };
        foreach (var d in report.Defects) d.ProductionReportId = report.Id;

        ApplyTotals(order, operations, op, report, +1, now);
        return report;
    }

    /// <summary>PR9: hủy trong 24 giờ; chỉ người tạo hoặc quản lý (<paramref name="isManager"/>).</summary>
    public static void Void(ProductionReport report, ProductionOrder order, IReadOnlyList<ProductionOrderOperation> operations,
        string? reason, string? userId, bool isManager, DateTimeOffset now)
    {
        if (report.IsVoided)
            throw new ProductionRuleException(WorkOrderErrorCodes.AlreadyVoided, "Báo cáo đã hủy.", 409);
        if (!isManager && !string.Equals(report.ReportedByUserId, userId, StringComparison.Ordinal))
            throw new ProductionRuleException(WorkOrderErrorCodes.NotReportOwner, "Chỉ người tạo hoặc quản lý được hủy.", 403);
        if (now - report.ReportedAtUtc > VoidWindow)
            throw new ProductionRuleException(WorkOrderErrorCodes.VoidWindowExpired, "Quá 24 giờ, không hủy được.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ProductionRuleException(WorkOrderErrorCodes.ReasonRequired, "Cần nhập lý do hủy.");

        report.IsVoided = true;
        report.VoidReason = reason.Trim().Length > 300 ? reason.Trim()[..300] : reason.Trim();
        var op = report.OperationId is { } opId ? operations.FirstOrDefault(o => o.Id == opId) : null;
        ApplyTotals(order, operations, op, report, -1, now);
    }

    public static decimal ProgressPct(ProductionOrder order)
        => order.Quantity > 0 ? Math.Round(order.GoodQty / order.Quantity * 100m, 1) : 0m;

    private static void ApplyTotals(ProductionOrder order, IReadOnlyList<ProductionOrderOperation> operations, ProductionOrderOperation? op,
        ProductionReport r, int sign, DateTimeOffset now)
    {
        if (op is not null)
        {
            op.GoodQty += sign * r.GoodQty;
            op.ScrapQty += sign * r.ScrapQty;
            op.ReworkQty += sign * r.ReworkQty;
            op.UpdatedAtUtc = now;
        }

        var countsAsOutput = op is null || op.StepNo == operations.Max(o => o.StepNo);
        if (countsAsOutput) order.GoodQty += sign * r.GoodQty;
        order.ScrapQty += sign * r.ScrapQty;
        order.ReworkQty += sign * r.ReworkQty;
        order.UpdatedAtUtc = now;
    }
}
