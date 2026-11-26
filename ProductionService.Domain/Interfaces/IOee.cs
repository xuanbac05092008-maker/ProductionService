using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Domain.Interfaces;

/// <summary>Cấp thiết bị ISA-95 (giống enum <c>EquipmentLevel</c> của ConfigService).</summary>
public enum EquipmentLevel
{
    Site = 1,
    Area = 2,
    ProductionLine = 3,
    WorkCenter = 4,
    WorkUnit = 5
}

/// <summary>Máy/nút cây thiết bị từ ConfigService (<c>GET api/Stations/internal</c>).</summary>
public sealed record StationInfo(Guid Id, string? Code, string Name, Guid? ParentId, EquipmentLevel Level, bool IsOeeTracked);

/// <summary>R16 — master data OEE ở ConfigService (khóa nội bộ, cache 5 phút).</summary>
public interface IOeeMasterDirectory
{
    Task<IReadOnlyList<StationInfo>> GetStationsAsync(CancellationToken ct = default);
    /// <summary>CF9 — khung ca đã áp lịch ngày (ngày nghỉ không có khung).</summary>
    Task<IReadOnlyList<ShiftWindow>> GetPlannedWindowsAsync(Guid stationId, DateOnly from, DateOnly to, CancellationToken ct = default);
    /// <summary>CF14 — PRI (giây/đơn vị); null khi chưa khai báo.</summary>
    Task<decimal?> GetPriSecAsync(Guid stationId, Guid partId, DateOnly at, CancellationToken ct = default);
}

/// <summary>R16 — bảng <c>oee_results</c>.</summary>
public interface IOeeResultRepository
{
    /// <summary>Thêm/cập nhật theo (station, shift_date, shift_config); tăng <c>CalcVersion</c>. Kết quả đã final chỉ ghi đè khi <paramref name="force"/>.</summary>
    Task<bool> UpsertAsync(OeeResult result, bool force = false, CancellationToken ct = default);
    /// <summary>Kết quả có <c>PeriodStartUtc</c> trong [from, to).</summary>
    Task<IReadOnlyList<OeeResult>> QueryAsync(IReadOnlyCollection<Guid>? stationIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
}
