using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Domain.Interfaces;

// R13 — lưu trữ sự kiện trạng thái máy và sản lượng.

public interface IEquipmentStateRepository
{
    /// <summary>Event của máy chồng lên [from, ∞) — đủ để áp thay đổi trễ tới <paramref name="from"/>.</summary>
    Task<List<EquipmentStateEvent>> GetFromAsync(Guid stationId, DateTimeOffset from, CancellationToken ct = default);

    Task<IReadOnlyList<EquipmentStateEvent>> QueryAsync(Guid? stationId, DateTimeOffset from, DateTimeOffset to, EquipmentState? state, bool unassignedOnly, CancellationToken ct = default);

    Task<IReadOnlyList<EquipmentStateEvent>> GetOpenAsync(IReadOnlyCollection<Guid>? stationIds, CancellationToken ct = default);

    Task<EquipmentStateEvent?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Ghi các event mới và đã sửa (các event đã sửa là object được theo dõi từ các hàm Get*).</summary>
    Task SaveAsync(IEnumerable<EquipmentStateEvent> added, CancellationToken ct = default);
}

public interface IProductionCountRepository
{
    /// <summary>Cộng dồn vào bucket (station, bucket, source); idempotent theo <paramref name="messageId"/> khi có.</summary>
    Task<bool> AddAsync(Guid stationId, DateTimeOffset bucketStartUtc, decimal totalDelta, decimal rejectDelta,
        ProductionCountSource source, Guid? productionOrderId, Guid? messageId, CancellationToken ct = default);

    Task<IReadOnlyList<ProductionCount>> QueryAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
}

/// <summary>ConfigService CF4 — mã máy Edge → station (cache 5 phút).</summary>
public interface IStationDirectory
{
    Task<Guid?> ResolveByEdgeCodeAsync(string machineCode, CancellationToken ct = default);
}

public sealed record LossReasonInfo(Guid Id, LossCategory Category, bool IsManualEntryAllowed, bool IsActive, bool IsPlanned = false,
    string? Code = null, string? Name = null);

/// <summary>ConfigService CF10 — tra lý do dừng (cache 5 phút).</summary>
public interface ILossReasonDirectory
{
    Task<LossReasonInfo?> GetAsync(Guid id, CancellationToken ct = default);
}

/// <summary>WO đang chạy trên máy tại thời điểm (schedule slot + trạng thái InProgress).</summary>
public interface IRunningOrderResolver
{
    Task<Guid?> ResolveAsync(Guid stationId, DateTimeOffset at, CancellationToken ct = default);
}
