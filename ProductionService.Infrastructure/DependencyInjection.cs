using MassTransit;
using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductionService.Application.Configuration;
using ProductionService.Application.Services;
using ProductionService.Application.Services.Maintenance;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Clients;
using ProductionService.Infrastructure.Persistence;
using ProductionService.Infrastructure.Repositories;
using ProductionService.Infrastructure.Services;
using ProductionService.Infrastructure.Background;

namespace ProductionService.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddProductionInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var cs = configuration.GetConnectionString("SpcDatabase")
                 ?? configuration["ConnectionStrings:SpcDatabase"]
                 ?? throw new InvalidOperationException("ConnectionStrings:SpcDatabase is required.");

        var provider = (configuration["Database:Provider"] ?? "SqlServer").Trim();

        if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
            || provider.Equals("Mssql", StringComparison.OrdinalIgnoreCase)
            || provider.Equals("Sql", StringComparison.OrdinalIgnoreCase))
        {
            services.AddDbContext<ProductionDbContext, SqlServerProductionDbContext>(opt =>
                opt.UseSqlServer(cs, sql =>
                {
                    sql.EnableRetryOnFailure();
                    sql.MigrationsHistoryTable("__ef_migrations");
                }));
        }
        else
        {
            services.AddDbContext<ProductionDbContext, NpgsqlProductionDbContext>(opt =>
                opt.UseNpgsql(cs, npgsql =>
                {
                    npgsql.EnableRetryOnFailure();
                    npgsql.MigrationsHistoryTable("__ef_migrations");
                }));
        }

        services.Configure<MrpOptions>(configuration.GetSection(MrpOptions.SectionName));

        services.AddScoped<IProductionOrderRepository, ProductionOrderRepository>();
        services.AddScoped<IMrpRunRepository, MrpRunRepository>();
        services.AddScoped<IScheduleSlotRepository, ScheduleSlotRepository>();

        services.AddHttpClient<IBomCatalogClient, ConfigServiceBomClient>();
        services.AddHttpClient<IStockLevelClient, InventoryStockLevelClient>();

        services.AddScoped<IWorkOrderExecutionRepository, WorkOrderExecutionRepository>(); // R14
        services.AddHttpContextAccessor();
        services.AddHttpClient<IRoutingClient, ConfigServiceRoutingClient>();
        services.AddScoped<WorkOrderService>();
        services.AddScoped<MrpService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<ILaborEntryRepository, LaborEntryRepository>(); // Labor Management
        services.AddScoped<LaborService>();
        services.AddScoped<IPartDirectory>(sp => sp.GetRequiredService<ConfigDirectoryClient>()); // ERP B2MML
        services.AddScoped<ErpIntegrationService>();

        // R13 — sự kiện trạng thái máy + sản lượng từ MES.Edge
        services.AddMemoryCache();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new OeeRuntimeOptions
        {
            MinorStopThresholdSec = int.TryParse(configuration["Oee:MinorStopThresholdSec"], out var minor) ? minor : OeeSettings.DefaultMinorStopThresholdSec,
            FinalizeAfterHours = int.TryParse(configuration["Oee:FinalizeAfterHours"], out var fin) ? fin : OeeSettings.DefaultFinalizeAfterHours
        });
        services.AddSingleton<OfflineTracker>();
        // R32 — tham số OEE theo máy (bảng oee_settings; Oee:* chỉ là dự phòng)
        services.AddSingleton<OeeSettingsCache>();
        services.AddScoped<IOeeSettingsRepository, OeeSettingsRepository>();
        services.AddScoped<OeeSettingsService>();
        services.AddScoped<IOeeSettingsProvider>(sp => sp.GetRequiredService<OeeSettingsService>());
        // R16 — engine OEE: job 5 phút + hàng đợi PR21
        services.AddScoped<IOeeResultRepository, OeeResultRepository>();
        services.AddScoped<IOeeMasterDirectory>(sp => sp.GetRequiredService<ConfigDirectoryClient>());
        services.AddSingleton<OeeRecalcQueue>();
        services.AddScoped<OeeService>();
        services.AddHostedService<OeeCalculationWorker>();
        // R15 — API terminal
        services.AddScoped<TerminalService>();
        services.AddScoped<IdempotencyService>();
        services.AddScoped<ProductionService.Application.Reporting.ReportService>(); // R19
        // R31 — tín hiệu AI
        services.AddScoped<IAiSignalRepository, AiSignalRepository>();
        services.AddScoped<IMaintenanceStore, MaintenanceStore>();
        services.AddScoped<IProductionServiceClient, ProductionMaintenanceDataSource>();
        services.AddScoped<IMaintenanceExcel, MaintenanceExcel>();
        services.AddScoped<EquipmentAssetService>();
        services.AddScoped<MaintenanceService>();
        services.AddScoped<IMaintenanceOrderClient, LocalMaintenanceOrderClient>();
        services.AddHostedService<MaintenanceDueScanner>();
        services.AddScoped<AiSignalService>();
        // R21 — cảnh báo gửi NotificationService
        services.AddSingleton<AlertDedup>();
        services.AddScoped<IAlertPublisher, MassTransitAlertPublisher>();
        services.AddScoped<AlertService>();
        services.AddScoped<ControlChartService>();   // R22
        services.AddScoped<IEquipmentStateRepository, EquipmentStateRepository>();
        services.AddScoped<IProductionCountRepository, ProductionCountRepository>();
        services.AddScoped<IRunningOrderResolver, RunningOrderResolver>();
<<<<<<< Updated upstream
=======
        var automaticMachineCodes = (configuration["Production:AutoReport:MachineCodes"] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        services.AddSingleton(new AutomaticProductionReportOptions
        {
            Enabled = bool.TryParse(configuration["Production:AutoReport:Enabled"], out var autoReportOn) && autoReportOn,
            MachineCodes = new HashSet<string>(automaticMachineCodes, StringComparer.OrdinalIgnoreCase)
        });
        services.AddScoped<IAutomaticProductionReporter, AutomaticProductionReportService>();
        // R48/R70 — sản lượng báo cáo → Kho (backflush + nhập thành phẩm) qua outbox inventory_sync_requests
        static Guid? OptionalGuid(string? v) => Guid.TryParse(v, out var g) ? g : null;
        services.AddSingleton(new InventorySyncOptions
        {
            Enabled = bool.TryParse(configuration["Production:InventorySync:Enabled"], out var syncOn) && syncOn,
            MaterialWarehouseId = OptionalGuid(configuration["Production:InventorySync:MaterialWarehouseId"]),
            FinishedGoodsWarehouseId = OptionalGuid(configuration["Production:InventorySync:FinishedGoodsWarehouseId"]),
            BatchSize = int.TryParse(configuration["Production:InventorySync:BatchSize"], out var batch) && batch > 0 ? batch : 20
        });
        services.AddScoped<IInventorySyncRepository, InventorySyncRepository>();
        services.AddHttpClient<IInventorySyncClient, InventorySyncClient>();
        services.AddHttpClient<IInternalBomClient, InternalBomClient>();
        services.AddScoped<InventorySyncService>();
        services.AddScoped<IInventorySyncRequester>(sp => sp.GetRequiredService<InventorySyncService>());
        services.AddHostedService<ProductionService.Infrastructure.Background.InventorySyncWorker>();
        // R70 P4 — giám sát tham số quy trình theo Tag (routing Min/Max ↔ Historian latest) khi công đoạn chạy
        services.AddSingleton(new ProcessMonitorOptions
        {
            Enabled = !bool.TryParse(configuration["Production:ProcessMonitor:Enabled"], out var monitorOn) || monitorOn,
            IntervalSeconds = int.TryParse(configuration["Production:ProcessMonitor:IntervalSeconds"], out var monitorSec) && monitorSec > 0 ? monitorSec : 60
        });
        services.AddScoped<IProcessParameterRepository, ProcessParameterRepository>();
        services.AddHttpClient<IRoutingParameterClient, RoutingParameterClient>();
        services.AddHttpClient<IHistorianLatestClient, HistorianLatestClient>();
        services.AddScoped<ProcessParameterMonitorService>();
        services.AddHostedService<ProcessParameterMonitorWorker>();
>>>>>>> Stashed changes
        services.AddHttpClient<ConfigDirectoryClient>();
        services.AddScoped<IStationDirectory>(sp => sp.GetRequiredService<ConfigDirectoryClient>());
        services.AddScoped<ILossReasonDirectory>(sp => sp.GetRequiredService<ConfigDirectoryClient>());
        services.AddScoped<EquipmentStateService>();
        services.AddHostedService<OfflineWatcherService>();
        AddEdgeMessaging(services, configuration);

        return services;
    }

    /// <summary>
    /// R13 — MassTransit (Q1): hàng đợi riêng của ProductionService bind vào exchange fanout của MES.Edge.
    /// Không gọi ConfigureEndpoints để tránh queue tự đặt tên (giống MES.Historian).
    /// </summary>
    private static void AddEdgeMessaging(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMassTransit(x =>
        {
            x.AddConsumer<EquipmentStateChangedConsumer>(c => c.ConcurrentMessageLimit = 1);
            x.AddConsumer<ProductionCountConsumer>(c => c.ConcurrentMessageLimit = 1);
            x.AddConsumer<ConnectorStatusConsumer>(c => c.ConcurrentMessageLimit = 1);

            x.UsingRabbitMq((ctx, cfg) =>
            {
                cfg.Host(configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672/");
                cfg.UseMessageRetry(r => r.Exponential(5, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5)));

                void Endpoint<TConsumer>(string queue, string exchange) where TConsumer : class, IConsumer
                    => cfg.ReceiveEndpoint(queue, e =>
                    {
                        e.Durable = true;
                        e.AutoDelete = false;
                        e.Bind(exchange, b => { b.ExchangeType = "fanout"; b.Durable = true; });
                        e.ConfigureConsumer<TConsumer>(ctx);
                    });

                Endpoint<EquipmentStateChangedConsumer>("nmi.production.equipment-state", "nmi.equipment-state");
                Endpoint<ProductionCountConsumer>("nmi.production.production-count", "nmi.production-count");
                Endpoint<ConnectorStatusConsumer>("nmi.production.connector-status", "nmi.connector.status");

                // R21 — cảnh báo phát sang NotificationService
                cfg.Message<MES.Contracts.Notifications.DowntimeAlertEvent>(m => m.SetEntityName("mes.downtime.alert"));
                cfg.Message<MES.Contracts.Notifications.OeeBelowTargetEvent>(m => m.SetEntityName("mes.oee.below-target"));
                cfg.Message<MES.Contracts.Notifications.AiSignalReceivedEvent>(m => m.SetEntityName("mes.ai-signal.received"));
                cfg.Message<MES.Contracts.Notifications.SpcTrendAlarmEvent>(m => m.SetEntityName("spc.trend.alarm"));   // R22
                cfg.Message<ProductionService.Application.Messaging.MaintenanceDueEvent>(m => m.SetEntityName("mes.maintenance.due"));
                cfg.Message<ProductionService.Application.Messaging.MaintenanceOverdueEvent>(m => m.SetEntityName("mes.maintenance.overdue"));
            });
        });
    }
}
