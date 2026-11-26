namespace ProductionService.Domain.Entities;

/// <summary>Trạng thái xử lý tín hiệu AI (R31).</summary>
public enum AiSignalState
{
    Open = 0,
    Acknowledged = 1,
    Dismissed = 2,
    /// <summary>Đã chuyển thành lệnh bảo trì ở ProductionService (PR35).</summary>
    Converted = 3
}

public enum AiFeedbackVerdict
{
    Correct = 0,
    Incorrect = 1,
    AlreadyKnown = 2
}

/// <summary>
/// Bảng <c>ai_signals</c> (R31): tín hiệu L2 do AIService đẩy sang. Tín hiệu chỉ là <b>gợi ý</b> —
/// không tự đổi trạng thái WO/lot, không tự tạo lệnh bảo trì (quy tắc 18).
/// </summary>
public class AiSignal
{
    /// <summary>= <c>l2_signal.id</c> của AIService (idempotent).</summary>
    public Guid Id { get; set; }
    public string DetectorCode { get; set; } = default!;
    public Guid? StationId { get; set; }
    public string SubjectKind { get; set; } = default!;
    public string SubjectId { get; set; } = default!;
    public string? SubjectLabel { get; set; }
    public DateTimeOffset DetectedAtUtc { get; set; }
    public DateTimeOffset WindowFromUtc { get; set; }
    public DateTimeOffset WindowToUtc { get; set; }
    public string Explanation { get; set; } = default!;
    public string EvidenceJson { get; set; } = "{}";
    public decimal Confidence { get; set; }
    public string? Recommendation { get; set; }
    public decimal? PredictedValue { get; set; }
    public string? PredictedUnit { get; set; }
    public AiSignalState State { get; set; } = AiSignalState.Open;
    public DateTimeOffset ReceivedAtUtc { get; set; }
    /// <summary>Lệnh bảo trì đã tạo từ tín hiệu (ProductionService GS9).</summary>
    public Guid? MaintenanceOrderId { get; set; }
    public string? MaintenanceOrderNo { get; set; }
    public List<AiSignalFeedback> Feedback { get; set; } = new();
}

/// <summary>Bảng <c>ai_signal_feedback</c> (R31): phản hồi của người dùng tại hiện trường.</summary>
public class AiSignalFeedback
{
    public Guid Id { get; set; }
    public Guid SignalId { get; set; }
    public string UserId { get; set; } = default!;
    public AiFeedbackVerdict Verdict { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    /// <summary>Đã đồng bộ vào vòng hiệu chỉnh AI cũ (PR36).</summary>
    public DateTimeOffset? SyncedAtUtc { get; set; }
}
