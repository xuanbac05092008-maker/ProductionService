using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Interfaces;

public interface IScheduleSlotRepository
{
    Task<ScheduleSlot?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<ScheduleSlot>> GetByStationAsync(Guid stationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    /// <summary>Mọi khung giờ giao với [from, to) trên tất cả trạm — dữ liệu Gantt (R44).</summary>
    Task<IReadOnlyList<ScheduleSlot>> GetInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    Task<IReadOnlyList<ScheduleSlot>> GetByProductionOrderAsync(Guid productionOrderId, CancellationToken ct = default);
    Task<bool> HasOverlapAsync(Guid stationId, DateTimeOffset startUtc, DateTimeOffset endUtc, Guid? excludeSlotId, CancellationToken ct = default);
    Task CreateAsync(ScheduleSlot model, CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
}
