using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Interfaces;

public interface ILaborEntryRepository
{
    Task<LaborEntry?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<LaborEntry?> GetOpenByUserAsync(string userId, CancellationToken ct = default);
    /// <summary>Bản ghi giao với [from, to) (bản ghi mở tính tới hiện tại), lọc theo lệnh/người nếu có.</summary>
    Task<IReadOnlyList<LaborEntry>> QueryAsync(Guid? productionOrderId, string? userId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken ct = default);
    Task CreateAsync(LaborEntry entry, CancellationToken ct = default);
    Task<bool> UpdateAsync(LaborEntry entry, CancellationToken ct = default);
}

/// <summary>Tra Part theo mã (ConfigService nội bộ) — dùng khi nhận lịch sản xuất từ ERP.</summary>
public interface IPartDirectory
{
    Task<Guid?> ResolvePartIdAsync(string codeOrId, CancellationToken ct = default);
}
