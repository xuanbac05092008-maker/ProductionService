using MassTransit;
using MES.Edge.Infrastructure.Messaging.RabbitMq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductionService.Application.Services;
using ProductionService.Domain.Services;

namespace ProductionService.Infrastructure.Messaging;

// R13 — tiêu thụ sự kiện máy từ MES.Edge. Mỗi consumer xử lý tuần tự (ConcurrentMessageLimit = 1) để dòng thời gian không bị ghi đua.

public class EquipmentStateChangedConsumer : IConsumer<EquipmentStateChangedMessage>
{
    private readonly EquipmentStateService _service;
    public EquipmentStateChangedConsumer(EquipmentStateService service) => _service = service;

    public Task Consume(ConsumeContext<EquipmentStateChangedMessage> context)
    {
        var m = context.Message;
        return _service.HandleStateChangedAsync(m.MachineCode, m.State, ToUtc(m.ChangedAtUtc),
            m.MessageId == Guid.Empty ? context.MessageId ?? Guid.NewGuid() : m.MessageId, context.CancellationToken);
    }

    internal static DateTimeOffset ToUtc(DateTime dt) => new(DateTime.SpecifyKind(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt, DateTimeKind.Utc));
}

public class ProductionCountConsumer : IConsumer<ProductionCountMessage>
{
    private readonly EquipmentStateService _service;
    public ProductionCountConsumer(EquipmentStateService service) => _service = service;

    public Task Consume(ConsumeContext<ProductionCountMessage> context)
    {
        var m = context.Message;
        return _service.HandleCountAsync(m.MachineCode, EquipmentStateChangedConsumer.ToUtc(m.BucketStartUtc), m.TotalDelta, m.RejectDelta,
            m.MessageId == Guid.Empty ? context.MessageId ?? Guid.NewGuid() : m.MessageId, context.CancellationToken);
    }
}

/// <summary>Quy tắc 4 — ghi nhận mất kết nối; kết nối lại thì đóng Offline.</summary>
public class ConnectorStatusConsumer : IConsumer<ConnectorStatusMessage>
{
    private readonly OfflineTracker _tracker;
    private readonly EquipmentStateService _service;

    public ConnectorStatusConsumer(OfflineTracker tracker, EquipmentStateService service)
    {
        _tracker = tracker;
        _service = service;
    }

    public async Task Consume(ConsumeContext<ConnectorStatusMessage> context)
    {
        var m = context.Message;
        if (string.IsNullOrWhiteSpace(m.MachineCode)) return;
        var at = m.OccurredAt == default ? DateTimeOffset.UtcNow : EquipmentStateChangedConsumer.ToUtc(m.OccurredAt);
        if (_tracker.Observe(m.MachineCode, m.Status, at))
            await _service.MarkReconnectedAsync(m.MachineCode, at, context.CancellationToken);
    }
}

/// <summary>Mỗi 15 s: máy mất kết nối quá 60 s thì mở event Offline tại thời điểm mất kết nối.</summary>
public class OfflineWatcherService : BackgroundService
{
    private readonly OfflineTracker _tracker;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<OfflineWatcherService> _logger;

    public OfflineWatcherService(OfflineTracker tracker, IServiceScopeFactory scopes, ILogger<OfflineWatcherService> logger)
    {
        _tracker = tracker;
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var (machine, since) in _tracker.DueOffline(DateTimeOffset.UtcNow))
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<EquipmentStateService>().MarkOfflineAsync(machine, since, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[R13] Không mở được event Offline cho {Machine}", machine);
                }
            }
        }
    }
}
