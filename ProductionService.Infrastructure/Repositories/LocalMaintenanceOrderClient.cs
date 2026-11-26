using ProductionService.Application.DTOs.Maintenance;
using ProductionService.Application.Services.Maintenance;
using ProductionService.Domain.Interfaces;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>PR35 tạo lệnh bảo trì nội bộ, không gọi HTTP sang service khác.</summary>
public sealed class LocalMaintenanceOrderClient : IMaintenanceOrderClient
{
    private readonly MaintenanceService _maintenance;

    public LocalMaintenanceOrderClient(MaintenanceService maintenance) => _maintenance = maintenance;

    public async Task<MaintenanceOrderCreated> CreateFromAiSignalAsync(Guid stationId, Guid aiSignalId, int priority,
        string? findings, CancellationToken ct = default)
    {
        var order = await _maintenance.CreateInternalOrderAsync(
            new InternalOrderRequest(stationId, "Predictive", priority, aiSignalId, findings), ct);
        return new MaintenanceOrderCreated(order.Id, order.OrderNo);
    }
}
