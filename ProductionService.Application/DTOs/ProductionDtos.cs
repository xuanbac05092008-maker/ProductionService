namespace ProductionService.Application.DTOs;

// ── Work Order ───────────────────────────────────────────────────────────────
public class ProductionOrderDto
{
    public string Id { get; set; } = default!;
    public string OrderNo { get; set; } = default!;
    public string PartId { get; set; } = default!;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public string Status { get; set; } = default!;
    public string? RoutingId { get; set; }
    public string? BomId { get; set; }
    public string? MrpSuggestionId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset? ReleasedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    // R14 (PR1)
    public int Priority { get; set; }
    public DateTimeOffset? PlannedStartUtc { get; set; }
    public DateTimeOffset? ActualStartUtc { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal ReworkQty { get; set; }
    public decimal ProgressPct { get; set; }
    public string? HoldReason { get; set; }
    public DateTimeOffset? HeldAtUtc { get; set; }
    public string? CreatedByUserId { get; set; }
    public string? ReleasedByUserId { get; set; }
}

public class CreateProductionOrderRequestDto
{
    public string PartId { get; set; } = default!;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public string? RoutingId { get; set; }
    public string? BomId { get; set; }
    public string? Note { get; set; }
    /// <summary>R14 (PR2): 1 = cao nhất … 5; mặc định 3.</summary>
    public int? Priority { get; set; }
    public DateTimeOffset? PlannedStartUtc { get; set; }
}

public class UpdateProductionOrderRequestDto
{
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public string? RoutingId { get; set; }
    public string? BomId { get; set; }
    public string? Note { get; set; }
    /// <summary>R14 (PR2): 1 = cao nhất … 5; mặc định 3.</summary>
    public int? Priority { get; set; }
    public DateTimeOffset? PlannedStartUtc { get; set; }
}

// ── MRP ──────────────────────────────────────────────────────────────────────
public class MrpDemandItemDto
{
    public string PartId { get; set; } = default!;
    public decimal Quantity { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
}

public class RunMrpRequestDto
{
    public List<MrpDemandItemDto> Items { get; set; } = new();
}

public class MrpRunDto
{
    public string Id { get; set; } = default!;
    public DateTimeOffset RunAtUtc { get; set; }
    public string? RequestedByUserId { get; set; }
    public string Status { get; set; } = default!;
    public string? Error { get; set; }
    public List<PlannedOrderSuggestionDto> Suggestions { get; set; } = new();
}

public class PlannedOrderSuggestionDto
{
    public string Id { get; set; } = default!;
    public string MrpRunId { get; set; } = default!;
    public string PartId { get; set; } = default!;
    public string Type { get; set; } = default!;
    public decimal GrossRequirement { get; set; }
    public decimal AvailableStock { get; set; }
    public decimal NetRequirement { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public string Status { get; set; } = default!;
    public string? CreatedProductionOrderId { get; set; }
    public string? Note { get; set; }
}

// ── Schedule / Capacity ──────────────────────────────────────────────────────
public class ScheduleSlotDto
{
    public string Id { get; set; } = default!;
    public string ProductionOrderId { get; set; } = default!;
    public string StationId { get; set; } = default!;
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public string? AssignedUserId { get; set; }
    public string? Note { get; set; }
}

public class CreateScheduleSlotRequestDto
{
    public string ProductionOrderId { get; set; } = default!;
    public string StationId { get; set; } = default!;
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public string? AssignedUserId { get; set; }
    public string? Note { get; set; }
}

public class CapacityDto
{
    public string StationId { get; set; } = default!;
    public DateTimeOffset FromUtc { get; set; }
    public DateTimeOffset ToUtc { get; set; }
    public double TotalHours { get; set; }
    public double BookedHours { get; set; }
    public double AvailableHours { get; set; }
    /// <summary>true khi TotalHours tính theo khung ca CF9 (trừ nghỉ có kế hoạch); false = giờ lịch thô.</summary>
    public bool ShiftBased { get; set; }
    public List<ScheduleSlotDto> Slots { get; set; } = new();
}

// ── R44 — lập lịch hữu hạn năng lực theo ca + Gantt ─────────────────────────
public class AutoScheduleRequestDto
{
    /// <summary>Mốc bắt đầu xếp lịch; mặc định hiện tại.</summary>
    public DateTimeOffset? FromUtc { get; set; }
    /// <summary>Chân trời lập lịch (ngày), 1..28.</summary>
    public int HorizonDays { get; set; } = 7;
    /// <summary>Lệnh cần xếp; rỗng = mọi lệnh Planned/Released chưa có khung giờ.</summary>
    public List<string> ProductionOrderIds { get; set; } = new();
    /// <summary>false = chỉ mô phỏng (preview); true = ghi schedule_slots + PlannedStartUtc.</summary>
    public bool Apply { get; set; }
}

public class GanttBarDto
{
    public string? SlotId { get; set; }
    public string ProductionOrderId { get; set; } = default!;
    public string? OrderNo { get; set; }
    public int? StepNo { get; set; }
    public string StationId { get; set; } = default!;
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public bool IsLate { get; set; }
    public string? Note { get; set; }
}

public class ScheduledOrderDto
{
    public string ProductionOrderId { get; set; } = default!;
    public string OrderNo { get; set; } = default!;
    public int Priority { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public DateTimeOffset? PlannedStartUtc { get; set; }
    public DateTimeOffset? PlannedEndUtc { get; set; }
    public bool IsLate { get; set; }
    /// <summary>NO_ROUTING, ALREADY_SCHEDULED, NO_OPERATIONS, STEP_WITHOUT_STATION:n, NO_CAPACITY:n.</summary>
    public string? UnscheduledReason { get; set; }
}

public class AutoScheduleResultDto
{
    public DateTimeOffset FromUtc { get; set; }
    public DateTimeOffset ToUtc { get; set; }
    public bool Applied { get; set; }
    public List<ScheduledOrderDto> Orders { get; set; } = new();
    public List<GanttBarDto> Bars { get; set; } = new();
}

// ── R14 — công đoạn và báo cáo sản lượng ─────────────────────────────────────
public sealed record OperationDto(Guid Id, int StepNo, Guid OperationId, Guid? StationId, decimal PlannedQty,
    decimal GoodQty, decimal ScrapQty, decimal ReworkQty, string Status, DateTimeOffset? ActualStartUtc, DateTimeOffset? ActualEndUtc);

public sealed record ReportDefectDto(Guid DefectCodeId, decimal Qty);

public sealed record CreateProductionReportRequest(Guid? OperationId, Guid? StationId, Guid? ShiftConfigId, DateOnly? ShiftDate,
    decimal GoodQty, decimal ScrapQty, decimal ReworkQty, Guid? LotId, List<ReportDefectDto>? Defects, string? Note);

public sealed record ProductionReportDto(Guid Id, Guid ProductionOrderId, Guid? OperationId, Guid StationId, Guid? ShiftConfigId,
    DateOnly? ShiftDate, decimal GoodQty, decimal ScrapQty, decimal ReworkQty, Guid? LotId, string Source, DateTimeOffset ReportedAtUtc,
    string ReportedByUserId, bool IsVoided, string? VoidReason, string? Note, IReadOnlyList<ReportDefectDto> Defects);

public sealed record ReasonRequest(string? Reason);
