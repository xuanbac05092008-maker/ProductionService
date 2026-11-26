namespace ProductionService.Domain.Interfaces;

/// <summary>Thông tin BOM lấy từ ConfigService (GET api/boms/active-by-part/{partId}).</summary>
public sealed record BomInfo(Guid BomId, IReadOnlyList<BomComponent> Components);

/// <summary>Dòng BOM; UseType/AlternateGroup/Position theo R46 (mặc định: vật tư tiêu hao, không thay thế).</summary>
public sealed record BomComponent(Guid ComponentPartId, decimal Quantity, decimal ScrapRatePercent,
    string UseType = "Consumed", string? AlternateGroup = null, int Position = 0);

/// <summary>Client đọc BOM active của Part từ ConfigService.</summary>
public interface IBomCatalogClient
{
    Task<BomInfo?> GetActiveBomAsync(Guid partId, CancellationToken ct = default);
}

/// <summary>Client đọc tồn khả dụng từ InventoryService (GET api/stock/level).</summary>
public interface IStockLevelClient
{
    /// <summary>false khi InventoryService:BaseUrl không được cấu hình (module Kho đang tắt).</summary>
    bool IsConfigured { get; }

    Task<decimal> GetAvailableAsync(Guid partId, CancellationToken ct = default);
}
