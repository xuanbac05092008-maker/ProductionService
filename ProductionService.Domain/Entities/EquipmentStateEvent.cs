namespace ProductionService.Domain.Entities;

/// <summary>Trạng thái máy trong ProductionService (R13, ISO 22400).</summary>
public enum EquipmentState
{
    Running = 1,
    Idle = 2,
    Setup = 3,
    Down = 4,
    PlannedStop = 5,
    Offline = 6
}

public enum EquipmentEventSource
{
    Auto = 0,
    Manual = 1,
    Split = 2
}

public enum ProductionCountSource
{
    Auto = 0,
    Manual = 1
}

/// <summary>Bảng <c>equipment_state_events</c> (R13). <c>EndedAtUtc</c> null = đang diễn ra.</summary>
public class EquipmentStateEvent
{
    public Guid Id { get; set; }
    public Guid StationId { get; set; }
    public EquipmentState State { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public Guid? LossReasonId { get; set; }
    public EquipmentEventSource Source { get; set; }
    public Guid? ProductionOrderId { get; set; }
    public string? ReasonAssignedByUserId { get; set; }
    public DateTimeOffset? ReasonAssignedAtUtc { get; set; }
    public string? Note { get; set; }
    public Guid? SourceMessageId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }

    public bool IsOpen => EndedAtUtc is null;
    public bool Contains(DateTimeOffset t) => StartedAtUtc <= t && (EndedAtUtc is null || t < EndedAtUtc);
    public double? DurationSec => EndedAtUtc is { } end ? (end - StartedAtUtc).TotalSeconds : null;
}

/// <summary>Bảng <c>production_counts</c> (R13): bucket 1 phút.</summary>
public class ProductionCount
{
    public Guid Id { get; set; }
    public Guid StationId { get; set; }
    public DateTimeOffset BucketStartUtc { get; set; }
    public decimal TotalQty { get; set; }
    public decimal RejectQty { get; set; }
    public ProductionCountSource Source { get; set; }
    public Guid? ProductionOrderId { get; set; }
}

/// <summary>Lỗi nghiệp vụ có mã; middleware trả <see cref="Status"/> (mặc định 422) body <c>{ code, message }</c>.</summary>
public sealed class ProductionRuleException : Exception
{
    public ProductionRuleException(string code, string? message = null, int status = 422) : base(message ?? code)
    {
        Code = code;
        Status = status;
    }

    public string Code { get; }
    public int Status { get; }
}
