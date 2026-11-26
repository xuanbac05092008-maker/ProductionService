using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Domain.Interfaces;

/// <summary>Bộ lọc PR1 (mở rộng <c>GET api/work-orders</c>).</summary>
public sealed record WorkOrderFilter(ProductionOrderStatus? Status, Guid? PartId, string? Search,
    Guid? StationId = null, int? Priority = null, DateTimeOffset? From = null, DateTimeOffset? To = null);

/// <summary>R14 — thực thi WO: công đoạn, báo cáo sản lượng, idempotency. Mọi ghi của một thao tác nằm trong một SaveChanges.</summary>
public interface IWorkOrderExecutionRepository
{
    Task<IReadOnlyList<ProductionOrder>> QueryAsync(WorkOrderFilter filter, CancellationToken ct = default);
    Task<IReadOnlyList<ProductionOrderOperation>> GetOperationsAsync(Guid orderId, CancellationToken ct = default);
    Task<IReadOnlyList<ProductionReport>> GetReportsAsync(Guid orderId, CancellationToken ct = default);
    Task<ProductionReport?> GetReportAsync(Guid reportId, CancellationToken ct = default);
    /// <summary>R16 — báo cáo chưa hủy của máy có <c>ReportedAtUtc</c> trong [from, to).</summary>
    Task<IReadOnlyList<ProductionReport>> GetStationReportsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>
    /// Ghi nguyên tử: trạng thái/số lượng của WO, công đoạn (thêm mới hoặc cập nhật), báo cáo mới,
    /// báo cáo bị hủy và khóa idempotency.
    /// </summary>
    Task SaveAsync(ProductionOrder order, IEnumerable<ProductionOrderOperation>? operations = null,
        ProductionReport? newReport = null, ProductionReport? voidedReport = null, IdempotencyRecord? idempotency = null,
        CancellationToken ct = default);

    /// <summary>Khóa còn hạn (tạo sau <paramref name="notBeforeUtc"/>) của endpoint; null nếu chưa có.</summary>
    Task<IdempotencyRecord?> FindIdempotencyAsync(Guid key, string endpoint, DateTimeOffset notBeforeUtc, CancellationToken ct = default);

    /// <summary>R15 — lưu khóa idempotency riêng (PR13, PR15, PR16), dọn khóa quá 24 giờ.</summary>
    Task SaveIdempotencyAsync(IdempotencyRecord record, CancellationToken ct = default);
}

/// <summary>Đọc routing từ ConfigService (<c>GET api/Routings/{id}</c>).</summary>
public interface IRoutingClient
{
    /// <summary>false khi thiếu <c>ConfigService:BaseUrl</c>: release không tạo công đoạn.</summary>
    bool IsConfigured { get; }

    /// <summary>null khi không tìm thấy routing.</summary>
    Task<IReadOnlyList<RoutingStepInfo>?> GetStepsAsync(Guid routingId, CancellationToken ct = default);
}

/// <summary>R32 — bảng <c>oee_settings</c> (nhỏ: một dòng mặc định + ghi đè theo máy).</summary>
public interface IOeeSettingsRepository
{
    Task<IReadOnlyList<OeeSettings>> GetAllAsync(CancellationToken ct = default);
    /// <summary>Thêm hoặc cập nhật dòng theo <see cref="OeeSettings.StationId"/> (null = mặc định nhà máy).</summary>
    Task UpsertAsync(OeeSettings settings, CancellationToken ct = default);
    /// <summary>Xóa ghi đè của máy; false nếu không có.</summary>
    Task<bool> DeleteAsync(Guid stationId, CancellationToken ct = default);
}
