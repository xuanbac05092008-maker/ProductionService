using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Abstractions.Maintenance;

public sealed record AssetQuery(Guid? StationId, AssetStatus? Status, string? Search, int Page = 1, int PageSize = 50);

public sealed record OrderQuery(Guid? AssetId, Guid? StationId, MaintenanceOrderStatus? Status, MaintenanceOrderType? Type,
    DateTimeOffset? From, DateTimeOffset? To);

/// <summary>Mốc hiệu chuẩn dụng cụ đo để gộp vào lịch GS10.</summary>
public sealed record CalibrationDueRow(Guid GageId, string GageCode, DateTimeOffset DueDateUtc, string Status);

/// <summary>
/// Kho dữ liệu tài sản/bảo trì (R20). Trả về entity đang được theo dõi: sửa rồi gọi <see cref="SaveChangesAsync"/> một lần.
/// </summary>
public interface IMaintenanceStore
{
    // Tài sản
    Task<EquipmentAsset?> GetAssetAsync(Guid id, CancellationToken ct = default);
    Task<EquipmentAsset?> GetAssetByCodeAsync(string assetCode, CancellationToken ct = default);
    Task<EquipmentAsset?> GetActiveAssetOnStationAsync(Guid stationId, CancellationToken ct = default);
    Task<(IReadOnlyList<EquipmentAsset> Items, int Total)> QueryAssetsAsync(AssetQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<EquipmentAsset>> GetAssetsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
    void AddAsset(EquipmentAsset asset);
    void RemoveAsset(EquipmentAsset asset);
    void AddHistory(EquipmentAssetHistory history);
    Task<IReadOnlyList<EquipmentAssetHistory>> GetHistoryAsync(Guid assetId, CancellationToken ct = default);
    Task<bool> HasOpenOrdersAsync(Guid assetId, CancellationToken ct = default);

    // Kế hoạch
    Task<MaintenancePlan?> GetPlanAsync(Guid id, CancellationToken ct = default);
    Task<MaintenancePlan?> GetPlanByCodeAsync(string code, CancellationToken ct = default);
    Task<IReadOnlyList<MaintenancePlan>> QueryPlansAsync(Guid? assetId, bool activeOnly, CancellationToken ct = default);
    void AddPlan(MaintenancePlan plan);
    void RemovePlan(MaintenancePlan plan);

    // Lệnh
    Task<MaintenanceOrder?> GetOrderAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<MaintenanceOrder>> QueryOrdersAsync(OrderQuery query, CancellationToken ct = default);
    Task<int> CountOrdersCreatedOnAsync(DateTimeOffset day, CancellationToken ct = default);
    void AddOrder(MaintenanceOrder order);

    // Hiệu chuẩn (chỉ đọc, cho lịch chung GS10)
    Task<IReadOnlyList<CalibrationDueRow>> GetCalibrationDueAsync(int year, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Kết quả OEE rút gọn đọc từ ProductionService PR20.</summary>
public sealed record OeeResultRow(Guid StationId, DateTimeOffset PeriodStartUtc, DateTimeOffset PeriodEndUtc, long AptSec);

/// <summary>
/// Client đọc ProductionService bằng khóa nội bộ (quy tắc 3). Thiếu <c>ProductionService:BaseUrl</c> hoặc service tắt
/// → ném <see cref="MaintenanceRuleException"/> mã <c>PRODUCTION_UNAVAILABLE</c> (503).
/// </summary>
public interface IProductionServiceClient
{
    bool IsConfigured { get; }
    /// <summary>PR20 — kết quả OEE của máy trong kỳ (dùng cho Σ APT).</summary>
    Task<IReadOnlyList<OeeResultRow>> GetOeeResultsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    /// <summary>PR11 — các lần dừng do hỏng (state Down, nhóm tổn thất Breakdown) của máy trong kỳ.</summary>
    Task<IReadOnlyList<BreakdownEvent>> GetBreakdownsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
}

/// <summary>Đọc/ghi Excel cho tài sản và báo cáo bảo trì (ClosedXML ở tầng Infrastructure).</summary>
public interface IMaintenanceExcel
{
    /// <summary>Đọc sheet danh sách máy (mặc định <c>MAY EP NHUA</c>): trả về từng dòng đã ánh xạ kèm lỗi.</summary>
    (IReadOnlyList<AssetImportRow> Rows, IReadOnlyList<ImportError> Errors) ReadAssets(System.IO.Stream stream, string? sheetName);
    byte[] WriteTable(string sheetName, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<object?>> rows);
}

public sealed record AssetImportRow(int RowNumber, string AssetCode, string Name, string? Manufacturer, string? Model, string? SerialNumber,
    DateTimeOffset? ReceivedDateUtc, decimal? Tonnage, string? Department);

public sealed record ImportError(int Row, string Message);
