using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProductionService.Infrastructure.Persistence.Entities;

[Table("production_orders")]
public class ProductionOrderEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("order_no")]
    [Required]
    [MaxLength(100)]
    public string OrderNo { get; set; } = default!;

    [Column("part_id")]
    public Guid PartId { get; set; }

    [Column("quantity")]
    [Precision(18, 6)]
    public decimal Quantity { get; set; }

    [Column("unit")]
    [MaxLength(50)]
    public string? Unit { get; set; }

    [Column("due_date_utc")]
    public DateTimeOffset? DueDateUtc { get; set; }

    [Column("status")]
    public int Status { get; set; }

    [Column("routing_id")]
    public Guid? RoutingId { get; set; }

    [Column("bom_id")]
    public Guid? BomId { get; set; }

    [Column("mrp_suggestion_id")]
    public Guid? MrpSuggestionId { get; set; }

    [Column("note")]
    public string? Note { get; set; }

    [Column("released_at_utc")]
    public DateTimeOffset? ReleasedAtUtc { get; set; }

    [Column("completed_at_utc")]
    public DateTimeOffset? CompletedAtUtc { get; set; }

    [Column("created_at_utc")]
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [Column("updated_at_utc")]
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    // R14 — thực tế WO (default/check cấu hình ở WorkOrderExecutionModel)
    [Column("priority")]
    public int Priority { get; set; } = 3;

    [Column("planned_start_utc")]
    public DateTimeOffset? PlannedStartUtc { get; set; }

    [Column("actual_start_utc")]
    public DateTimeOffset? ActualStartUtc { get; set; }

    [Column("good_qty")]
    [Precision(18, 6)]
    public decimal GoodQty { get; set; }

    [Column("scrap_qty")]
    [Precision(18, 6)]
    public decimal ScrapQty { get; set; }

    [Column("rework_qty")]
    [Precision(18, 6)]
    public decimal ReworkQty { get; set; }

    [Column("hold_reason")]
    [MaxLength(500)]
    public string? HoldReason { get; set; }

    [Column("held_at_utc")]
    public DateTimeOffset? HeldAtUtc { get; set; }

    [Column("status_before_hold")]
    public int? StatusBeforeHold { get; set; }

    [Column("created_by_user_id")]
    [MaxLength(100)]
    public string? CreatedByUserId { get; set; }

    [Column("released_by_user_id")]
    [MaxLength(100)]
    public string? ReleasedByUserId { get; set; }
}

[Table("mrp_runs")]
public class MrpRunEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("run_at_utc")]
    public DateTimeOffset RunAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [Column("requested_by_user_id")]
    [MaxLength(100)]
    public string? RequestedByUserId { get; set; }

    [Column("status")]
    public int Status { get; set; }

    [Column("error")]
    public string? Error { get; set; }

    public List<PlannedOrderSuggestionEntity> Suggestions { get; set; } = new();
}

[Table("planned_order_suggestions")]
public class PlannedOrderSuggestionEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("mrp_run_id")]
    public Guid MrpRunId { get; set; }

    [Column("part_id")]
    public Guid PartId { get; set; }

    [Column("type")]
    public int Type { get; set; }

    [Column("gross_requirement")]
    [Precision(18, 6)]
    public decimal GrossRequirement { get; set; }

    [Column("available_stock")]
    [Precision(18, 6)]
    public decimal AvailableStock { get; set; }

    [Column("net_requirement")]
    [Precision(18, 6)]
    public decimal NetRequirement { get; set; }

    [Column("due_date_utc")]
    public DateTimeOffset? DueDateUtc { get; set; }

    [Column("status")]
    public int Status { get; set; }

    [Column("created_production_order_id")]
    public Guid? CreatedProductionOrderId { get; set; }

    [Column("note")]
    public string? Note { get; set; }

    public MrpRunEntity? MrpRun { get; set; }
}

[Table("schedule_slots")]
public class ScheduleSlotEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("production_order_id")]
    public Guid ProductionOrderId { get; set; }

    [Column("station_id")]
    public Guid StationId { get; set; }

    [Column("start_utc")]
    public DateTimeOffset StartUtc { get; set; }

    [Column("end_utc")]
    public DateTimeOffset EndUtc { get; set; }

    [Column("assigned_user_id")]
    [MaxLength(100)]
    public string? AssignedUserId { get; set; }

    [Column("note")]
    public string? Note { get; set; }

    [Column("created_at_utc")]
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
