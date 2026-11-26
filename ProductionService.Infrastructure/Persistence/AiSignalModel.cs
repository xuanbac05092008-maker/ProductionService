using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>Mapping EF cho R31 (ai_signals, ai_signal_feedback).</summary>
internal static class AiSignalModel
{
    public static void Configure(ModelBuilder b, bool isNpgsql)
    {
        string C(string column) => isNpgsql ? $"\"{column}\"" : $"[{column}]";
        var json = isNpgsql ? "jsonb" : "nvarchar(max)";

        b.Entity<AiSignal>(e =>
        {
            e.ToTable("ai_signals", t =>
            {
                t.HasCheckConstraint("ck_ai_signals_confidence", $"{C("confidence")} >= 0 AND {C("confidence")} <= 1");
                t.HasCheckConstraint("ck_ai_signals_explanation", $"LEN({C("explanation")}) > {AiSignalRules.MinExplanationLength}"
                    .Replace("LEN(", isNpgsql ? "LENGTH(" : "LEN("));
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.DetectorCode).HasColumnName("detector_code").HasMaxLength(50).IsRequired();
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasMaxLength(30).IsRequired();
            e.Property(x => x.SubjectId).HasColumnName("subject_id").HasMaxLength(100).IsRequired();
            e.Property(x => x.SubjectLabel).HasColumnName("subject_label").HasMaxLength(200);
            e.Property(x => x.DetectedAtUtc).HasColumnName("detected_at_utc");
            e.Property(x => x.WindowFromUtc).HasColumnName("window_from_utc");
            e.Property(x => x.WindowToUtc).HasColumnName("window_to_utc");
            e.Property(x => x.Explanation).HasColumnName("explanation").IsRequired();
            e.Property(x => x.EvidenceJson).HasColumnName("evidence").HasColumnType(json).HasDefaultValue("{}");
            e.Property(x => x.Confidence).HasColumnName("confidence").HasPrecision(4, 3);
            e.Property(x => x.Recommendation).HasColumnName("recommendation");
            e.Property(x => x.PredictedValue).HasColumnName("predicted_value").HasPrecision(18, 4);
            e.Property(x => x.PredictedUnit).HasColumnName("predicted_unit").HasMaxLength(20);
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc");
            e.Property(x => x.MaintenanceOrderId).HasColumnName("maintenance_order_id");
            e.Property(x => x.MaintenanceOrderNo).HasColumnName("maintenance_order_no").HasMaxLength(50);
            e.HasMany(x => x.Feedback).WithOne().HasForeignKey(f => f.SignalId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.StationId, x.DetectedAtUtc }).HasDatabaseName("ix_ai_signals_station_time");
            e.HasIndex(x => x.State).HasDatabaseName("ix_ai_signals_state");
        });

        b.Entity<AiSignalFeedback>(e =>
        {
            e.ToTable("ai_signal_feedback");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SignalId).HasColumnName("signal_id");
            e.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(100).IsRequired();
            e.Property(x => x.Verdict).HasColumnName("verdict");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(1000);
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.SyncedAtUtc).HasColumnName("synced_at_utc");
            e.HasIndex(x => new { x.SignalId, x.UserId }).IsUnique().HasDatabaseName("ux_ai_signal_feedback_user");
            e.HasIndex(x => x.SyncedAtUtc).HasDatabaseName("ix_ai_signal_feedback_synced");
        });
    }
}
