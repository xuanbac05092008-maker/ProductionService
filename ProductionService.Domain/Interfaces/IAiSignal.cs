using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Interfaces;

/// <summary>R31 — bảng <c>ai_signals</c> và <c>ai_signal_feedback</c>.</summary>
public interface IAiSignalRepository
{
    /// <summary>Kèm phản hồi.</summary>
    Task<AiSignal?> GetAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<AiSignal>> QueryAsync(Guid? stationId, string? detectorCode, AiSignalState? state, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken ct = default);
    Task AddAsync(AiSignal signal, CancellationToken ct = default);
    /// <summary>Lưu thay đổi của tín hiệu (trạng thái, phản hồi mới/sửa).</summary>
    Task SaveAsync(AiSignal signal, CancellationToken ct = default);
    /// <summary>Phản hồi tạo/sửa sau <paramref name="since"/> (mặc định: chưa đồng bộ).</summary>
    Task<IReadOnlyList<AiSignalFeedback>> GetFeedbackAsync(DateTimeOffset? since, CancellationToken ct = default);
    Task MarkFeedbackSyncedAsync(IReadOnlyCollection<Guid> feedbackIds, DateTimeOffset syncedAtUtc, CancellationToken ct = default);
}

/// <summary>Kết quả GS9 của ProductionService.</summary>
public sealed record MaintenanceOrderCreated(Guid MaintenanceOrderId, string OrderNo);

/// <summary>
/// R31/PR35 — tạo lệnh bảo trì ở ProductionService (GS9, khóa nội bộ). ProductionService tắt → ném
/// <see cref="ProductionRuleException"/> mã <c>MAINTENANCE_UNAVAILABLE</c> (503).
/// </summary>
public interface IMaintenanceOrderClient
{
    Task<MaintenanceOrderCreated> CreateFromAiSignalAsync(Guid stationId, Guid aiSignalId, int priority, string? findings,
        CancellationToken ct = default);
}
