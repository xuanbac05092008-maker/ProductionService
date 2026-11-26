using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Interfaces;

public interface IProductionOrderRepository
{
    Task<ProductionOrder?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<ProductionOrder>> GetAllAsync(
        ProductionOrderStatus? status, string? partId, string? search, CancellationToken ct = default);
    Task CreateAsync(ProductionOrder model, CancellationToken ct = default);
    Task<bool> UpdateAsync(ProductionOrder model, CancellationToken ct = default);
    Task<bool> SetStatusAsync(string id, ProductionOrderStatus status, CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
    Task<int> CountCreatedTodayAsync(CancellationToken ct = default);
}
