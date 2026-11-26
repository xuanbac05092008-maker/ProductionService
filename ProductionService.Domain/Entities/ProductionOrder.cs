namespace ProductionService.Domain.Entities;

public enum ProductionOrderStatus
{
    Planned = 0,
    Released = 1,
    Dispatched = 2,
    InProgress = 3,
    Completed = 4,
    Closed = 5,
    Cancelled = 6,
    /// <summary>R14 — tạm giữ (B2MML <c>RequestState</c> Held). Resume trả về <see cref="ProductionOrder.StatusBeforeHold"/>.</summary>
    Held = 7
}

/// <summary>
/// Lệnh sản xuất (Work Order) — aggregate trung tâm của ProductionService
/// (docs/tu-van-manufacturing-management-qone-mes.md §3.1).
/// Vòng đời: Planned → Released → Dispatched → InProgress → Completed → Closed; Released/Dispatched/InProgress ⇄ Held.
/// </summary>
public class ProductionOrder
{
    public Guid Id { get; set; }
    public string OrderNo { get; set; } = default!;
    public Guid PartId { get; set; }
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public ProductionOrderStatus Status { get; set; } = ProductionOrderStatus.Planned;
    /// <summary>Routing từ ConfigService.</summary>
    public Guid? RoutingId { get; set; }
    /// <summary>BOM từ ConfigService.</summary>
    public Guid? BomId { get; set; }
    /// <summary>Đề xuất MRP đã sinh ra lệnh này (nếu có).</summary>
    public Guid? MrpSuggestionId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset? ReleasedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    // ── R14 — thực tế (ISA-95 JobOrder.Priority, SegmentResponse) ──
    /// <summary>1 = cao nhất … 5; mặc định 3.</summary>
    public int Priority { get; set; } = 3;
    public DateTimeOffset? PlannedStartUtc { get; set; }
    /// <summary>Set khi start lần đầu, không đổi sau đó.</summary>
    public DateTimeOffset? ActualStartUtc { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal ReworkQty { get; set; }
    public string? HoldReason { get; set; }
    public DateTimeOffset? HeldAtUtc { get; set; }
    public ProductionOrderStatus? StatusBeforeHold { get; set; }
    public string? CreatedByUserId { get; set; }
    public string? ReleasedByUserId { get; set; }

    public bool CanTransitionTo(ProductionOrderStatus next) => (Status, next) switch
    {
        (ProductionOrderStatus.Planned, ProductionOrderStatus.Released) => true,
        (ProductionOrderStatus.Planned, ProductionOrderStatus.Cancelled) => true,
        (ProductionOrderStatus.Released, ProductionOrderStatus.Dispatched) => true,
        (ProductionOrderStatus.Released, ProductionOrderStatus.Cancelled) => true,
        (ProductionOrderStatus.Dispatched, ProductionOrderStatus.InProgress) => true,
        (ProductionOrderStatus.Dispatched, ProductionOrderStatus.Cancelled) => true,
        (ProductionOrderStatus.InProgress, ProductionOrderStatus.Completed) => true,
        (ProductionOrderStatus.Completed, ProductionOrderStatus.Closed) => true,
        (ProductionOrderStatus.Released or ProductionOrderStatus.Dispatched or ProductionOrderStatus.InProgress, ProductionOrderStatus.Held) => true,
        (ProductionOrderStatus.Held, ProductionOrderStatus.Cancelled) => true,
        (ProductionOrderStatus.Held, _) => StatusBeforeHold == next,
        _ => false
    };
}
