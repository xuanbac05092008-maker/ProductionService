using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>Mapping EF cho giờ công (labor_entries).</summary>
internal static class LaborModel
{
    public static void Configure(ModelBuilder b, bool isNpgsql)
    {
        string C(string column) => isNpgsql ? $"\"{column}\"" : $"[{column}]";

        b.Entity<LaborEntry>(e =>
        {
            e.ToTable("labor_entries", t =>
                t.HasCheckConstraint("ck_labor_entries_range", $"{C("end_utc")} IS NULL OR {C("end_utc")} >= {C("start_utc")}"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.ProductionOrderId).HasColumnName("production_order_id");
            e.Property(x => x.OperationId).HasColumnName("operation_id");
            e.Property(x => x.StationId).HasColumnName("station_id");
            e.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(100).IsRequired();
            e.Property(x => x.EmployeeCode).HasColumnName("employee_code").HasMaxLength(50);
            e.Property(x => x.StartUtc).HasColumnName("start_utc");
            e.Property(x => x.EndUtc).HasColumnName("end_utc");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id").HasMaxLength(100);
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Ignore(x => x.IsOpen);
            e.HasIndex(x => new { x.UserId, x.EndUtc }).HasDatabaseName("ix_labor_entries_user_open");
            e.HasIndex(x => new { x.ProductionOrderId, x.StartUtc }).HasDatabaseName("ix_labor_entries_order_start");
            e.HasIndex(x => x.StartUtc).HasDatabaseName("ix_labor_entries_start");
        });
    }
}
