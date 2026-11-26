using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductionService.Application.Messaging;
using ProductionService.Application.Services;
using ProductionService.Application.Services.Maintenance;
using ProductionService.Domain.Services;

namespace ProductionService.Infrastructure.Background;

/// <summary>
/// R20b quy tắc 1 — quét hạn bảo trì mỗi 6 giờ (cùng mẫu <see cref="GageCalibrationScanner"/>):
/// phát <see cref="MaintenanceDueEvent"/> khi còn ≤ LeadDays hoặc đủ giờ chạy, <see cref="MaintenanceOverdueEvent"/> khi quá hạn.
/// </summary>
public sealed class MaintenanceDueScanner : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly ILogger<MaintenanceDueScanner> _logger;
    private readonly IServiceProvider _sp;

    public MaintenanceDueScanner(ILogger<MaintenanceDueScanner> logger, IServiceProvider sp)
    {
        _logger = logger;
        _sp = sp;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ScanOnceAsync(stoppingToken); }
            catch (Exception ex) { _logger.LogError(ex, "[R20b] Quét hạn bảo trì lỗi"); }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task ScanOnceAsync(CancellationToken ct)
    {
        using var scope = _sp.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<MaintenanceService>();
        var publisher = scope.ServiceProvider.GetRequiredService<IAlertPublisher>();

        foreach (var (plan, asset, state) in await service.ScanDueAsync(ct))
        {
            var payload = new MaintenanceDueEvent
            {
                PlanId = plan.Id,
                PlanCode = plan.Code,
                PlanName = plan.Name,
                AssetId = asset.Id,
                AssetCode = asset.AssetCode,
                StationId = asset.StationId,
                TriggerType = plan.TriggerType.ToString(),
                NextDueAtUtc = plan.NextDueAtUtc,
                DetectedAtUtc = DateTimeOffset.UtcNow
            };
            if (state == MaintenanceDueState.Overdue)
                await publisher.PublishAsync(new MaintenanceOverdueEvent
                {
                    PlanId = payload.PlanId, PlanCode = payload.PlanCode, PlanName = payload.PlanName, AssetId = payload.AssetId,
                    AssetCode = payload.AssetCode, StationId = payload.StationId, TriggerType = payload.TriggerType,
                    NextDueAtUtc = payload.NextDueAtUtc, DetectedAtUtc = payload.DetectedAtUtc
                }, ct);
            else
                await publisher.PublishAsync(payload, ct);
        }
    }
}
