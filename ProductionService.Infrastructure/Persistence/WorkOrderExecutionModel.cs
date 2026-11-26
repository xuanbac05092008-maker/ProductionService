using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Infrastructure.Persistence.Entities;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>Mapping EF cho R14 (cột mới của production_orders, production_order_operations, production_reports, idempotency_keys).</summary>
internal static class WorkOrderExecutionModel
{
    public static void Configure(ModelBuilder b, bool isNpgsql)
    {
        string C(string column) => isNpgsql ? $"\"{column}\"" : $"[{column}]";

        b.Entity<ProductionOrderEntity>(e =>
        {
            // WO cũ nhận priority 3, số lượng 0 khi thêm cột
            e.Property(x => x.Priority).HasDefaultValue(3).HasSentinel(0);
            e.Property(x => x.GoodQty).HasDefaultValue(0m);
            e.Property(x => x.ScrapQty).HasDefaultValue(0m);
            e.Property(x => x.ReworkQty).HasDefaultValue(0m);
            e.HasIndex(x => x.Priority).HasDatabaseName("ix_production_orders_priority");
            e.ToTable(t => t.HasCheckConstraint("ck_production_orders_priority", $"{C("priority")} BETWEEN 1 AND 5"));
        });

        b.Entity<ProductionOrderOperation>(e =>
        {
            e.ToTable("production_order_operations", t =>
            {
                t.HasCheckConstraint("ck_production_order_operations_planned_qty", $"{C("planned_qty")} > 0");
                t.HasCheckConstraint("ck_production_order_operations_end", $"{C("actual_end_utc")} IS NULL OR {C("actual_start_utc")} IS NULL OR {C("actual_end_utc")} >= {C("actual_start_utc")}");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ProductionOrderId).HasColumnName("production_order_id");
            e.Property(x => x.RoutingStepId).HasColumnName("routing_step_id");
            e.Property(x => x.StepNo).HasColumnName("step_no");
            e.Property(x => x.OperationId).HasColumnName("operation_id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.PlannedQty).HasColumnName("planned_qty").HasPrecision(18, 6);
            e.Property(x => x.GoodQty).HasColumnName("good_qty").HasPrecision(18, 6);
            e.Property(x => x.ScrapQty).HasColumnName("scrap_qty").HasPrecision(18, 6);
            e.Property(x => x.ReworkQty).HasColumnName("rework_qty").HasPrecision(18, 6);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.ActualStartUtc).HasColumnName("actual_start_utc");
            e.Property(x => x.ActualEndUtc).HasColumnName("actual_end_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasOne<ProductionOrderEntity>().WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProductionOrderId, x.StepNo }).IsUnique().HasDatabaseName("ux_production_order_operations_order_step");
            e.HasIndex(x => x.StationId).HasDatabaseName("ix_production_order_operations_station");
        });

        b.Entity<ProductionReport>(e =>
        {
            e.ToTable("production_reports", t => t.HasCheckConstraint("ck_production_reports_qty",
                $"{C("good_qty")} >= 0 AND {C("scrap_qty")} >= 0 AND {C("rework_qty")} >= 0 AND {C("good_qty")} + {C("scrap_qty")} + {C("rework_qty")} > 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ProductionOrderId).HasColumnName("production_order_id");
            e.Property(x => x.OperationId).HasColumnName("operation_id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.ShiftConfigId).HasColumnName("shift_config_id");
            e.Property(x => x.ShiftDate).HasColumnName("shift_date");
            e.Property(x => x.GoodQty).HasColumnName("good_qty").HasPrecision(18, 6);
            e.Property(x => x.ScrapQty).HasColumnName("scrap_qty").HasPrecision(18, 6);
            e.Property(x => x.ReworkQty).HasColumnName("rework_qty").HasPrecision(18, 6);
            e.Property(x => x.LotId).HasColumnName("lot_id");
            e.Property(x => x.Source).HasColumnName("source");
            e.Property(x => x.ReportedAtUtc).HasColumnName("reported_at_utc");
            e.Property(x => x.ReportedByUserId).HasColumnName("reported_by_user_id").HasMaxLength(100).IsRequired();
            e.Property(x => x.IsVoided).HasColumnName("is_voided");
            e.Property(x => x.VoidReason).HasColumnName("void_reason").HasMaxLength(300);
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
            e.HasOne<ProductionOrderEntity>().WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ProductionOrderOperation>().WithMany().HasForeignKey(x => x.OperationId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Defects).WithOne().HasForeignKey(x => x.ProductionReportId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ProductionOrderId).HasDatabaseName("ix_production_reports_order");
            e.HasIndex(x => new { x.StationId, x.ReportedAtUtc }).HasDatabaseName("ix_production_reports_station_time");
        });

        b.Entity<ProductionReportDefect>(e =>
        {
            e.ToTable("production_report_defects", t => t.HasCheckConstraint("ck_production_report_defects_qty", $"{C("qty")} > 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ProductionReportId).HasColumnName("production_report_id");
            e.Property(x => x.DefectCodeId).HasColumnName("defect_code_id");
            e.Property(x => x.Qty).HasColumnName("qty").HasPrecision(18, 6);
            e.HasIndex(x => x.DefectCodeId).HasDatabaseName("ix_production_report_defects_code");
        });

        b.Entity<IdempotencyRecord>(e =>
        {
            e.ToTable("idempotency_keys");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasColumnName("key");
            e.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(100).IsRequired();
            e.Property(x => x.ResponseJson).HasColumnName("response_json").IsRequired();
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.HasIndex(x => x.CreatedAtUtc).HasDatabaseName("ix_idempotency_keys_created");
        });
    }
}
