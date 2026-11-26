using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>Mapping EF cho R32 (oee_settings) và R16 (oee_results).</summary>
internal static class OeeModel
{
    public static void Configure(ModelBuilder b, bool isNpgsql)
    {
        string C(string column) => isNpgsql ? $"\"{column}\"" : $"[{column}]";

        b.Entity<OeeSettings>(e =>
        {
            e.ToTable("oee_settings", t =>
            {
                t.HasCheckConstraint("ck_oee_settings_target", $"{C("oee_target")} IS NULL OR ({C("oee_target")} >= 0 AND {C("oee_target")} <= 1)");
                t.HasCheckConstraint("ck_oee_settings_thresholds",
                    $"{C("minor_stop_threshold_sec")} >= 0 AND {C("finalize_after_hours")} >= 1"
                    + $" AND ({C("downtime_alert_after_min")} IS NULL OR {C("downtime_alert_after_min")} > 0)"
                    + $" AND ({C("unassigned_reason_alert_after_min")} IS NULL OR {C("unassigned_reason_alert_after_min")} > 0)");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.OeeTarget).HasColumnName("oee_target").HasPrecision(5, 4);
            e.Property(x => x.MinorStopThresholdSec).HasColumnName("minor_stop_threshold_sec").HasDefaultValue(OeeSettings.DefaultMinorStopThresholdSec).HasSentinel(-1);
            e.Property(x => x.DowntimeAlertAfterMin).HasColumnName("downtime_alert_after_min");
            e.Property(x => x.UnassignedReasonAlertAfterMin).HasColumnName("unassigned_reason_alert_after_min");
            e.Property(x => x.FinalizeAfterHours).HasColumnName("finalize_after_hours").HasDefaultValue(OeeSettings.DefaultFinalizeAfterHours).HasSentinel(-1);
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.Property(x => x.UpdatedByUserId).HasColumnName("updated_by_user_id").HasMaxLength(100);
            // Mỗi máy tối đa 1 ghi đè; dòng mặc định (station_id null) giữ duy nhất bằng upsert ở repository
            e.HasIndex(x => x.StationId).IsUnique().HasFilter(isNpgsql ? "\"station_id\" IS NOT NULL" : "[station_id] IS NOT NULL")
                .HasDatabaseName("ux_oee_settings_station");
        });

        b.Entity<OeeResult>(e =>
        {
            e.ToTable("oee_results", t => t.HasCheckConstraint("ck_oee_results_time",
                $"{C("pot_sec")} >= 0 AND {C("pdot_sec")} >= 0 AND {C("pbt_sec")} >= 0 AND {C("adot_sec")} >= 0 AND {C("aust_sec")} >= 0 AND {C("apt_sec")} >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.ShiftConfigId).HasColumnName("shift_config_id");
            e.Property(x => x.ShiftCode).HasColumnName("shift_code").HasMaxLength(50);
            e.Property(x => x.ShiftDate).HasColumnName("shift_date");
            e.Property(x => x.PeriodStartUtc).HasColumnName("period_start_utc");
            e.Property(x => x.PeriodEndUtc).HasColumnName("period_end_utc");
            e.Property(x => x.PotSec).HasColumnName("pot_sec");
            e.Property(x => x.PdotSec).HasColumnName("pdot_sec");
            e.Property(x => x.PbtSec).HasColumnName("pbt_sec");
            e.Property(x => x.AdotSec).HasColumnName("adot_sec");
            e.Property(x => x.AustSec).HasColumnName("aust_sec");
            e.Property(x => x.AptSec).HasColumnName("apt_sec");
            e.Property(x => x.PriQtySec).HasColumnName("pri_qty_sec").HasPrecision(18, 4);
            e.Property(x => x.ProducedQty).HasColumnName("produced_qty").HasPrecision(18, 6);
            e.Property(x => x.GoodQty).HasColumnName("good_qty").HasPrecision(18, 6);
            e.Property(x => x.ScrapQty).HasColumnName("scrap_qty").HasPrecision(18, 6);
            e.Property(x => x.ReworkQty).HasColumnName("rework_qty").HasPrecision(18, 6);
            e.Property(x => x.Availability).HasColumnName("availability").HasPrecision(9, 6);
            e.Property(x => x.Effectiveness).HasColumnName("effectiveness").HasPrecision(9, 6);
            e.Property(x => x.QualityRatio).HasColumnName("quality_ratio").HasPrecision(9, 6);
            e.Property(x => x.Oee).HasColumnName("oee").HasPrecision(9, 6);
            e.Property(x => x.EffectivenessOver100).HasColumnName("effectiveness_over_100");
            e.Property(x => x.MissingPriQty).HasColumnName("missing_pri_qty").HasPrecision(18, 6);
            e.Property(x => x.DataCoverage).HasColumnName("data_coverage").HasPrecision(5, 4);
            e.Property(x => x.IsFinal).HasColumnName("is_final");
            e.Property(x => x.CalcVersion).HasColumnName("calc_version");
            e.Property(x => x.CalculatedAtUtc).HasColumnName("calculated_at_utc");
            e.HasIndex(x => new { x.StationId, x.ShiftDate, x.ShiftConfigId }).IsUnique().HasDatabaseName("ux_oee_results_station_shift");
            e.HasIndex(x => x.PeriodStartUtc).HasDatabaseName("ix_oee_results_period_start");
        });
    }
}
