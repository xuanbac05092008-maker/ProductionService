using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>Mapping EF cho R20 (equipment_assets, equipment_asset_history, maintenance_plans, maintenance_orders).</summary>
internal static class MaintenanceModel
{
    public static void Configure(ModelBuilder b, bool isNpgsql)
    {
        string Json() => isNpgsql ? "jsonb" : "nvarchar(max)";
        string C(string column) => isNpgsql ? $"\"{column}\"" : $"[{column}]";

        b.Entity<EquipmentAsset>(e =>
        {
            e.ToTable("equipment_assets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.AssetCode).HasColumnName("asset_code").HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.EquipmentClassCode).HasColumnName("equipment_class_code").HasMaxLength(50);
            e.Property(x => x.Manufacturer).HasColumnName("manufacturer").HasMaxLength(200);
            e.Property(x => x.Model).HasColumnName("model").HasMaxLength(100);
            e.Property(x => x.SerialNumber).HasColumnName("serial_number").HasMaxLength(100);
            e.Property(x => x.ReceivedDateUtc).HasColumnName("received_date_utc");
            e.Property(x => x.CommissionedOn).HasColumnName("commissioned_on");
            e.Property(x => x.DepartmentId).HasColumnName("department_id");
            e.Property(x => x.Location).HasColumnName("location").HasMaxLength(200);
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.UrlImage).HasColumnName("url_image").HasMaxLength(500);
            e.Property(x => x.AttributesJson).HasColumnName("attributes").HasColumnType(Json()).HasDefaultValue("{}");
            e.Property(x => x.Remarks).HasColumnName("remarks");
            e.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true).HasSentinel(false);
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id").HasMaxLength(100);
            e.Property(x => x.CreatedByUserName).HasColumnName("created_by_user_name").HasMaxLength(200);
            e.HasIndex(x => x.AssetCode).IsUnique().HasDatabaseName("ux_equipment_assets_code");
            e.HasIndex(x => x.StationId).HasDatabaseName("ix_equipment_assets_station");
        });

        b.Entity<EquipmentAssetHistory>(e =>
        {
            e.ToTable("equipment_asset_history");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.AssetId).HasColumnName("asset_id");
            e.Property(x => x.ChangeType).HasColumnName("change_type").HasMaxLength(50).IsRequired();
            e.Property(x => x.SnapshotJson).HasColumnName("snapshot_json").HasColumnType(Json());
            e.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(500);
            e.Property(x => x.ChangedByUserId).HasColumnName("changed_by_user_id").HasMaxLength(100);
            e.Property(x => x.ChangedByUserName).HasColumnName("changed_by_user_name").HasMaxLength(200);
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.HasOne<EquipmentAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.AssetId, x.CreatedAtUtc }).HasDatabaseName("ix_equipment_asset_history_asset");
        });

        b.Entity<MaintenancePlan>(e =>
        {
            e.ToTable("maintenance_plans", t => t.HasCheckConstraint("ck_maintenance_plans_interval",
                $"({C("interval_days")} IS NULL OR {C("interval_days")} > 0) AND ({C("interval_run_hours")} IS NULL OR {C("interval_run_hours")} > 0)"
                + $" AND {C("lead_days")} >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.AssetId).HasColumnName("asset_id");
            e.Property(x => x.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(x => x.TriggerType).HasColumnName("trigger_type");
            e.Property(x => x.IntervalDays).HasColumnName("interval_days");
            e.Property(x => x.IntervalRunHours).HasColumnName("interval_run_hours");
            e.Property(x => x.LeadDays).HasColumnName("lead_days");
            e.Property(x => x.ChecklistJson).HasColumnName("checklist_json").HasColumnType(Json());
            e.Property(x => x.LastDoneAtUtc).HasColumnName("last_done_at_utc");
            e.Property(x => x.NextDueAtUtc).HasColumnName("next_due_at_utc");
            e.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true).HasSentinel(false);
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasOne<EquipmentAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_maintenance_plans_code");
            e.HasIndex(x => new { x.IsActive, x.NextDueAtUtc }).HasDatabaseName("ix_maintenance_plans_due");
        });

        b.Entity<MaintenanceOrder>(e =>
        {
            e.ToTable("maintenance_orders", t => t.HasCheckConstraint("ck_maintenance_orders_priority", $"{C("priority")} BETWEEN 1 AND 5"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(50).IsRequired();
            e.Property(x => x.AssetId).HasColumnName("asset_id");
            e.Property(x => x.StationIdSnapshot).HasColumnName("station_id_snapshot");
            e.Property(x => x.PlanId).HasColumnName("plan_id");
            e.Property(x => x.Type).HasColumnName("type");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.Priority).HasColumnName("priority").HasDefaultValue(3).HasSentinel(0);
            e.Property(x => x.DueAtUtc).HasColumnName("due_at_utc");
            e.Property(x => x.RequestedAtUtc).HasColumnName("requested_at_utc");
            e.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id").HasMaxLength(100);
            e.Property(x => x.AssignedToUserId).HasColumnName("assigned_to_user_id").HasMaxLength(100);
            e.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
            e.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
            e.Property(x => x.Findings).HasColumnName("findings");
            e.Property(x => x.ActionTaken).HasColumnName("action_taken");
            e.Property(x => x.ChecklistResultJson).HasColumnName("checklist_result_json").HasColumnType(Json());
            e.Property(x => x.StateEventId).HasColumnName("state_event_id");
            e.Property(x => x.AiSignalId).HasColumnName("ai_signal_id");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasOne<EquipmentAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<MaintenancePlan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.OrderNo).IsUnique().HasDatabaseName("ux_maintenance_orders_no");
            e.HasIndex(x => new { x.AssetId, x.RequestedAtUtc }).HasDatabaseName("ix_maintenance_orders_asset");
            e.HasIndex(x => x.Status).HasDatabaseName("ix_maintenance_orders_status");
        });
    }
}
