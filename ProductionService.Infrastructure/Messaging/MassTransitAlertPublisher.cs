using MassTransit;
using ProductionService.Application.Services;

namespace ProductionService.Infrastructure.Messaging;

/// <summary>R21 — phát cảnh báo lên RabbitMQ (exchange đặt tên ở <c>DependencyInjection</c>).</summary>
public class MassTransitAlertPublisher : IAlertPublisher
{
    private readonly IPublishEndpoint _publish;

    public MassTransitAlertPublisher(IPublishEndpoint publish) => _publish = publish;

    public Task PublishAsync<T>(T message, CancellationToken ct = default) where T : class => _publish.Publish(message, ct);
}
