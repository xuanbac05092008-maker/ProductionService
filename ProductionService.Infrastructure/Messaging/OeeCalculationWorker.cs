using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductionService.Application.Services;

namespace ProductionService.Infrastructure.Messaging;

/// <summary>
/// R16 quy tắc 11 — mỗi 5 phút tính lại các ca chưa chốt; đồng thời xử lý hàng đợi PR21.
/// </summary>
public class OeeCalculationWorker : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly OeeRecalcQueue _queue;
    private readonly ILogger<OeeCalculationWorker> _logger;

    public OeeCalculationWorker(IServiceScopeFactory scopes, OeeRecalcQueue queue, ILogger<OeeCalculationWorker> logger)
    {
        _scopes = scopes;
        _queue = queue;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(PeriodicAsync(stoppingToken), DrainQueueAsync(stoppingToken));

    private async Task PeriodicAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var n = await scope.ServiceProvider.GetRequiredService<OeeService>().RecalculateOpenShiftsAsync(ct);
                _logger.LogDebug("[R16] Đã tính {Count} ca", n);
                await scope.ServiceProvider.GetRequiredService<AlertService>().ScanAsync(ct);   // R21
                await scope.ServiceProvider.GetRequiredService<ControlChartService>().ScanAsync(ct);   // R22
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "[R16] Job tính OEE lỗi");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task DrainQueueAsync(CancellationToken ct)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<OeeService>().CalculateAndStoreAsync(job.StationId, job.Window, job.Force, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "[R16] Job {JobId}: lỗi tính {Station} {Date}", job.JobId, job.StationId, job.Window.ShiftDate);
            }
        }
    }
}
