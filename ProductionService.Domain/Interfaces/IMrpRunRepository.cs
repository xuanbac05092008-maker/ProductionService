using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Interfaces;

public interface IMrpRunRepository
{
    Task<MrpRun?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<MrpRun>> GetAllAsync(int limit, CancellationToken ct = default);
    Task CreateAsync(MrpRun model, CancellationToken ct = default);
    Task<PlannedOrderSuggestion?> GetSuggestionByIdAsync(string suggestionId, CancellationToken ct = default);
    Task<bool> UpdateSuggestionAsync(PlannedOrderSuggestion suggestion, CancellationToken ct = default);
}
