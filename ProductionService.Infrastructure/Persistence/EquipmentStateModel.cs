using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Infrastructure.Persistence.Entities;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>Message đã xử lý (idempotent cho ProductionCountMessage — R13).</summary>
public class ProcessedMessage
{
    public Guid MessageId { get; set; }
    public DateTimeOffset ProcessedAtUtc { get; set; }
}

/// <summary>Mapping EF cho R13 (equipment_state_events, production_counts, processed_messages).</summary>
internal static class EquipmentStateModel
{
    public static void Configure(ModelBuilder b, bool isNpgsql)
    {
        string NotNull(string column) => isNpgsql ? $"\"{column}\" IS NOT NULL" : $"[{column}] IS NOT NULL";
        string Null(string column) => isNpgsql ? $"\"{column}\" IS NULL" : $"[{column}] IS NULL";

        b.Entity<EquipmentStateEvent>(e =>
        {
            e.ToTable("equipment_state_events");
            e.HasKey(x => x.Id);
            e.Ignore(x => x.IsOpen);
            e.Ignore(x => x.DurationSec);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
            e.Property(x => x.EndedAtUtc).HasColumnName("ended_at_utc");
            e.Property(x => x.LossReasonId).HasColumnName("loss_reason_id");
            e.Property(x => x.Source).HasColumnName("source");
            e.Property(x => x.ProductionOrderId).HasColumnName("production_order_id");
            e.Property(x => x.ReasonAssignedByUserId).HasColumnName("reason_assigned_by_user_id").HasMaxLength(100);
            e.Property(x => x.ReasonAssignedAtUtc).HasColumnName("reason_assigned_at_utc");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(x => x.SourceMessageId).HasColumnName("source_message_id");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.HasOne<ProductionOrderEntity>().WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.StationId, x.StartedAtUtc }).HasDatabaseName("ix_equipment_state_events_station_start");
            e.HasIndex(x => x.SourceMessageId).IsUnique().HasFilter(NotNull("source_message_id")).HasDatabaseName("ux_equipment_state_events_message");
            // Tối đa 1 event mở mỗi máy
            e.HasIndex(x => x.StationId).IsUnique().HasFilter(Null("ended_at_utc")).HasDatabaseName("ux_equipment_state_events_open");
        });

        b.Entity<ProductionCount>(e =>
        {
            e.ToTable("production_counts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.BucketStartUtc).HasColumnName("bucket_start_utc");
            e.Property(x => x.TotalQty).HasColumnName("total_qty").HasPrecision(18, 6);
            e.Property(x => x.RejectQty).HasColumnName("reject_qty").HasPrecision(18, 6);
            e.Property(x => x.Source).HasColumnName("source");
            e.Property(x => x.ProductionOrderId).HasColumnName("production_order_id");
            e.HasOne<ProductionOrderEntity>().WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.StationId, x.BucketStartUtc, x.Source }).IsUnique().HasDatabaseName("ux_production_counts_station_bucket_source");
            e.ToTable(t => t.HasCheckConstraint("ck_production_counts_qty", isNpgsql
                ? "\"total_qty\" >= 0 AND \"reject_qty\" >= 0 AND \"reject_qty\" <= \"total_qty\""
                : "[total_qty] >= 0 AND [reject_qty] >= 0 AND [reject_qty] <= [total_qty]"));
        });

        b.Entity<ProcessedMessage>(e =>
        {
            e.ToTable("processed_messages");
            e.HasKey(x => x.MessageId);
            e.Property(x => x.MessageId).HasColumnName("message_id");
            e.Property(x => x.ProcessedAtUtc).HasColumnName("processed_at_utc");
        });
    }
}
