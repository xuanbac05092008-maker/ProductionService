using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Infrastructure.Persistence.Entities;

namespace ProductionService.Infrastructure.Persistence;

public class ProductionDbContext : DbContext
{
    public const string DefaultSchema = "production";

    public ProductionDbContext(DbContextOptions<ProductionDbContext> options) : base(options)
    {
    }

    // Cho lớp con theo provider (Migrations/SqlServer, Migrations/Npgsql)
    protected ProductionDbContext(DbContextOptions options) : base(options)
    {
    }

    public DbSet<ProductionOrderEntity> ProductionOrders => Set<ProductionOrderEntity>();
    public DbSet<MrpRunEntity> MrpRuns => Set<MrpRunEntity>();
    public DbSet<PlannedOrderSuggestionEntity> PlannedOrderSuggestions => Set<PlannedOrderSuggestionEntity>();
    public DbSet<ScheduleSlotEntity> ScheduleSlots => Set<ScheduleSlotEntity>();

    // R13 — sự kiện trạng thái máy, sản lượng
    public DbSet<EquipmentStateEvent> EquipmentStateEvents => Set<EquipmentStateEvent>();
    public DbSet<ProductionCount> ProductionCounts => Set<ProductionCount>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    // R14 — thực thi WO
    public DbSet<ProductionOrderOperation> ProductionOrderOperations => Set<ProductionOrderOperation>();
    public DbSet<ProductionReport> ProductionReports => Set<ProductionReport>();
    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    // R32 — tham số OEE
    public DbSet<OeeSettings> OeeSettings => Set<OeeSettings>();
    public DbSet<OeeResult> OeeResults => Set<OeeResult>(); // R16

    // R31 — tín hiệu AI
    public DbSet<AiSignal> AiSignals => Set<AiSignal>();
    public DbSet<AiSignalFeedback> AiSignalFeedback => Set<AiSignalFeedback>();

    // R20 — tài sản máy và bảo trì thuộc cùng bounded context sản xuất.
    public DbSet<EquipmentAsset> EquipmentAssets => Set<EquipmentAsset>();
    public DbSet<EquipmentAssetHistory> EquipmentAssetHistories => Set<EquipmentAssetHistory>();
    public DbSet<MaintenancePlan> MaintenancePlans => Set<MaintenancePlan>();
    public DbSet<MaintenanceOrder> MaintenanceOrders => Set<MaintenanceOrder>();

    // Labor Management — giờ công theo người × lệnh
    public DbSet<LaborEntry> LaborEntries => Set<LaborEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<ProductionOrderEntity>(entity =>
        {
            entity.HasIndex(x => x.OrderNo).IsUnique().HasDatabaseName("ux_production_orders_order_no");
            entity.HasIndex(x => x.PartId);
            entity.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<PlannedOrderSuggestionEntity>(entity =>
        {
            entity.HasOne(x => x.MrpRun)
                .WithMany(r => r.Suggestions)
                .HasForeignKey(x => x.MrpRunId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.PartId);
        });

        modelBuilder.Entity<ScheduleSlotEntity>(entity =>
        {
            entity.HasIndex(x => new { x.StationId, x.StartUtc });
            entity.HasIndex(x => x.ProductionOrderId);
        });

        EquipmentStateModel.Configure(modelBuilder, Database.IsNpgsql()); // R13
        WorkOrderExecutionModel.Configure(modelBuilder, Database.IsNpgsql()); // R14
        OeeModel.Configure(modelBuilder, Database.IsNpgsql()); // R32
        AiSignalModel.Configure(modelBuilder, Database.IsNpgsql()); // R31
        MaintenanceModel.Configure(modelBuilder, Database.IsNpgsql()); // R20
        LaborModel.Configure(modelBuilder, Database.IsNpgsql()); // Labor Management
    }
}
