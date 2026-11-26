using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

public sealed record AiSignalRequest(Guid Id, string DetectorCode, Guid? StationId, string SubjectKind, string SubjectId, string? SubjectLabel,
    DateTimeOffset DetectedAtUtc, DateTimeOffset WindowFromUtc, DateTimeOffset WindowToUtc, string Explanation, object? Evidence, decimal Confidence,
    string? Recommendation, decimal? PredictedValue, string? PredictedUnit);

public sealed record AiSignalDto(Guid Id, string DetectorCode, Guid? StationId, string SubjectKind, string SubjectId, string? SubjectLabel,
    DateTimeOffset DetectedAtUtc, DateTimeOffset WindowFromUtc, DateTimeOffset WindowToUtc, string Explanation, string EvidenceJson, decimal Confidence,
    string? Recommendation, decimal? PredictedValue, string? PredictedUnit, string State, DateTimeOffset ReceivedAtUtc, Guid? MaintenanceOrderId,
    string? MaintenanceOrderNo, string? MyVerdict, int FeedbackCount);

public sealed record AiFeedbackRequest(string Verdict, string? Note);

public sealed record AiFeedbackDto(Guid SignalId, string UserId, string Verdict, string? Note, DateTimeOffset CreatedAtUtc);

public sealed record ConvertToMaintenanceRequest(int Priority, string? AssignedToUserId);

/// <summary>
/// R31 — PR32–PR36: nhận tín hiệu AI (idempotent theo id), phản hồi người dùng, chuyển thành lệnh bảo trì ở ProductionService.
/// </summary>
public class AiSignalService
{
    private readonly IAiSignalRepository _repository;
    private readonly IMaintenanceOrderClient _maintenance;
    private readonly IAlertPublisher _alerts;
    private readonly TimeProvider _time;

    public AiSignalService(IAiSignalRepository repository, IMaintenanceOrderClient maintenance, IAlertPublisher alerts, TimeProvider time)
    {
        _repository = repository;
        _maintenance = maintenance;
        _alerts = alerts;
        _time = time;
    }

    /// <summary>PR32 — gửi lại cùng <c>id</c> trả về bản ghi đã có (không tạo trùng).</summary>
    public async Task<(AiSignalDto Dto, bool Created)> ReceiveAsync(AiSignalRequest request, CancellationToken ct = default)
    {
        if (await _repository.GetAsync(request.Id, ct) is { } existing) return (Map(existing, null), false);

        var now = _time.GetUtcNow();
        var signal = new AiSignal
        {
            Id = request.Id == Guid.Empty ? Guid.NewGuid() : request.Id,
            DetectorCode = request.DetectorCode?.Trim().ToUpperInvariant() ?? "",
            StationId = request.StationId,
            SubjectKind = request.SubjectKind,
            SubjectId = request.SubjectId,
            SubjectLabel = request.SubjectLabel,
            DetectedAtUtc = request.DetectedAtUtc,
            WindowFromUtc = request.WindowFromUtc,
            WindowToUtc = request.WindowToUtc,
            Explanation = request.Explanation?.Trim() ?? "",
            EvidenceJson = request.Evidence is null ? "{}" : System.Text.Json.JsonSerializer.Serialize(request.Evidence,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            Confidence = request.Confidence,
            Recommendation = request.Recommendation,
            PredictedValue = request.PredictedValue,
            PredictedUnit = request.PredictedUnit,
            State = AiSignalState.Open,
            ReceivedAtUtc = now
        };
        AiSignalRules.Validate(signal);
        await _repository.AddAsync(signal, ct);

        // R21 — báo cho người dùng (nhãn "gợi ý", không phải cảnh báo đỏ)
        await _alerts.PublishAsync(new MES.Contracts.Notifications.AiSignalReceivedEvent
        {
            EventId = Guid.NewGuid(),
            SignalId = signal.Id,
            DetectorCode = signal.DetectorCode,
            StationId = signal.StationId,
            SubjectLabel = signal.SubjectLabel ?? signal.SubjectId,
            Confidence = signal.Confidence,
            ExplanationShort = signal.Explanation.Length > 300 ? signal.Explanation[..300] : signal.Explanation
        }, ct);
        return (Map(signal, null), true);
    }

    /// <summary>PR33 — kèm phản hồi của chính người đang xem (<c>myVerdict</c>).</summary>
    public async Task<IReadOnlyList<AiSignalDto>> QueryAsync(Guid? stationId, string? detectorCode, AiSignalState? state, DateTimeOffset? from,
        DateTimeOffset? to, string? userId, CancellationToken ct = default)
        => (await _repository.QueryAsync(stationId, detectorCode, state, from, to, ct)).Select(s => Map(s, userId)).ToList();

    /// <summary>PR34.</summary>
    public async Task<bool> FeedbackAsync(Guid signalId, AiFeedbackRequest request, string userId, CancellationToken ct = default)
    {
        var signal = await _repository.GetAsync(signalId, ct);
        if (signal is null) return false;
        AiSignalRules.ApplyFeedback(signal, userId, AiSignalRules.ParseVerdict(request.Verdict), request.Note, _time.GetUtcNow());
        await _repository.SaveAsync(signal, ct);
        return true;
    }

    /// <summary>PR35 — người dùng bấm chuyển; gọi ProductionService GS9 rồi đặt trạng thái Converted.</summary>
    public async Task<MaintenanceOrderCreated?> ConvertToMaintenanceAsync(Guid signalId, ConvertToMaintenanceRequest request, CancellationToken ct = default)
    {
        var signal = await _repository.GetAsync(signalId, ct);
        if (signal is null) return null;
        AiSignalRules.EnsureConvertible(signal);
        if (signal.StationId is not { } stationId)
            throw new ProductionRuleException(AiSignalErrorCodes.InvalidWindow, "Tín hiệu không gắn máy nên không tạo được lệnh bảo trì.");

        var order = await _maintenance.CreateFromAiSignalAsync(stationId, signal.Id, request.Priority,
            signal.Recommendation ?? signal.Explanation, ct);

        signal.State = AiSignalState.Converted;
        signal.MaintenanceOrderId = order.MaintenanceOrderId;
        signal.MaintenanceOrderNo = order.OrderNo;
        await _repository.SaveAsync(signal, ct);
        return order;
    }

    /// <summary>PR36 — endpoint tương thích cũ để đồng bộ phản hồi.</summary>
    public async Task<IReadOnlyList<AiFeedbackDto>> PullFeedbackAsync(DateTimeOffset? since, CancellationToken ct = default)
    {
        var rows = await _repository.GetFeedbackAsync(since, ct);
        await _repository.MarkFeedbackSyncedAsync(rows.Select(f => f.Id).ToList(), _time.GetUtcNow(), ct);
        return rows.Select(f => new AiFeedbackDto(f.SignalId, f.UserId, AiSignalRules.VerdictName(f.Verdict), f.Note, f.CreatedAtUtc)).ToList();
    }

    private static AiSignalDto Map(AiSignal s, string? userId)
    {
        var mine = userId is null ? null : s.Feedback.FirstOrDefault(f => f.UserId == userId);
        return new AiSignalDto(s.Id, s.DetectorCode, s.StationId, s.SubjectKind, s.SubjectId, s.SubjectLabel, s.DetectedAtUtc, s.WindowFromUtc,
            s.WindowToUtc, s.Explanation, s.EvidenceJson, s.Confidence, s.Recommendation, s.PredictedValue, s.PredictedUnit, s.State.ToString(),
            s.ReceivedAtUtc, s.MaintenanceOrderId, s.MaintenanceOrderNo, mine is null ? null : AiSignalRules.VerdictName(mine.Verdict), s.Feedback.Count);
    }
}
