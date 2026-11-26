namespace ProductionService.Domain.Entities;

/// <summary>ISA-95 <c>SegmentState</c> rút gọn.</summary>
public enum OperationStatus
{
    Pending = 0,
    InProgress = 1,
    Paused = 2,
    Completed = 3
}

public enum ProductionReportSource
{
    Manual = 0,
    Auto = 1
}

/// <summary>Bảng <c>production_order_operations</c> (R14): snapshot một cấp của routing khi release.</summary>
public class ProductionOrderOperation
{
    public Guid Id { get; set; }
    public Guid ProductionOrderId { get; set; }
    /// <summary>FK logic → ConfigService <c>routing_steps.id</c>.</summary>
    public Guid? RoutingStepId { get; set; }
    public int StepNo { get; set; }
    /// <summary>FK logic → ConfigService <c>operations.id</c>.</summary>
    public Guid OperationId { get; set; }
    /// <summary>FK logic → ConfigService <c>stations.id</c>.</summary>
    public Guid? StationId { get; set; }
    public decimal PlannedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal ReworkQty { get; set; }
    public OperationStatus Status { get; set; } = OperationStatus.Pending;
    public DateTimeOffset? ActualStartUtc { get; set; }
    public DateTimeOffset? ActualEndUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Bảng <c>production_reports</c> (R14): báo cáo tốt/phế/làm lại. Hủy bằng <see cref="IsVoided"/>, không xóa.</summary>
public class ProductionReport
{
    public Guid Id { get; set; }
    public Guid ProductionOrderId { get; set; }
    /// <summary>null = báo cáo cấp WO (WO không có routing).</summary>
    public Guid? OperationId { get; set; }
    public Guid StationId { get; set; }
    public Guid? ShiftConfigId { get; set; }
    public DateOnly? ShiftDate { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal ReworkQty { get; set; }
    /// <summary>FK logic → InventoryService <c>lots.id</c>.</summary>
    public Guid? LotId { get; set; }
    public ProductionReportSource Source { get; set; }
    public DateTimeOffset ReportedAtUtc { get; set; }
    public string ReportedByUserId { get; set; } = default!;
    public bool IsVoided { get; set; }
    public string? VoidReason { get; set; }
    public string? Note { get; set; }
    public List<ProductionReportDefect> Defects { get; set; } = new();
}

/// <summary>Bảng <c>production_report_defects</c> (R14): phân rã phế/làm lại theo mã lỗi (Pareto).</summary>
public class ProductionReportDefect
{
    public Guid Id { get; set; }
    public Guid ProductionReportId { get; set; }
    /// <summary>FK logic → ConfigService <c>defect_codes.id</c>.</summary>
    public Guid DefectCodeId { get; set; }
    public decimal Qty { get; set; }
}

/// <summary>Bảng <c>idempotency_keys</c>: header <c>Idempotency-Key</c> của PR7/PR13/PR15/PR16, giữ 24 giờ.</summary>
public class IdempotencyRecord
{
    public Guid Key { get; set; }
    public string Endpoint { get; set; } = default!;
    public string ResponseJson { get; set; } = default!;
    public DateTimeOffset CreatedAtUtc { get; set; }
}
