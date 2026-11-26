using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

public static class AiSignalErrorCodes
{
    public const string ExplanationTooShort = "EXPLANATION_TOO_SHORT";
    public const string ConfidenceOutOfRange = "CONFIDENCE_OUT_OF_RANGE";
    public const string UnknownDetector = "UNKNOWN_DETECTOR";
    public const string InvalidWindow = "INVALID_WINDOW";
    public const string AlreadyConverted = "ALREADY_CONVERTED";
    public const string MaintenanceUnavailable = "MAINTENANCE_UNAVAILABLE";
    public const string InvalidVerdict = "INVALID_VERDICT";
}

/// <summary>R31 — kiểm tín hiệu AI trước khi lưu (module-productionservice.md §3.9, §5 quy tắc 18).</summary>
public static class AiSignalRules
{
    public const int MinExplanationLength = 20;

    /// <summary>Mã use case của AIService.</summary>
    public static readonly string[] DetectorCodes = { "PERF_DECLINE", "LOW_OUTPUT", "ANOMALY", "QUALITY_RISK", "RUL", "IMPROVEMENT" };

    public static void Validate(AiSignal signal)
    {
        if (!DetectorCodes.Contains(signal.DetectorCode, StringComparer.Ordinal))
            throw new ProductionRuleException(AiSignalErrorCodes.UnknownDetector, $"detectorCode phải thuộc {string.Join("|", DetectorCodes)}.");
        if (string.IsNullOrWhiteSpace(signal.Explanation) || signal.Explanation.Trim().Length <= MinExplanationLength)
            throw new ProductionRuleException(AiSignalErrorCodes.ExplanationTooShort, $"Giải thích phải dài hơn {MinExplanationLength} ký tự.");
        if (signal.Confidence is < 0m or > 1m)
            throw new ProductionRuleException(AiSignalErrorCodes.ConfidenceOutOfRange, "confidence phải trong 0..1.");
        if (signal.WindowToUtc <= signal.WindowFromUtc)
            throw new ProductionRuleException(AiSignalErrorCodes.InvalidWindow, "windowTo phải sau windowFrom.");
        if (string.IsNullOrWhiteSpace(signal.SubjectKind) || string.IsNullOrWhiteSpace(signal.SubjectId))
            throw new ProductionRuleException(AiSignalErrorCodes.InvalidWindow, "Cần subjectKind và subjectId.", 400);
    }

    /// <summary>Quy tắc 18: chỉ người bấm mới chuyển tín hiệu thành lệnh bảo trì, và chỉ một lần.</summary>
    public static void EnsureConvertible(AiSignal signal)
    {
        if (signal.State == AiSignalState.Converted)
            throw new ProductionRuleException(AiSignalErrorCodes.AlreadyConverted, $"Tín hiệu đã chuyển thành lệnh {signal.MaintenanceOrderNo}.");
    }

    public static AiFeedbackVerdict ParseVerdict(string? verdict) => verdict?.Trim().ToLowerInvariant() switch
    {
        "correct" => AiFeedbackVerdict.Correct,
        "incorrect" => AiFeedbackVerdict.Incorrect,
        "alreadyknown" => AiFeedbackVerdict.AlreadyKnown,
        _ => throw new ProductionRuleException(AiSignalErrorCodes.InvalidVerdict, "verdict phải là correct|incorrect|alreadyKnown.", 400)
    };

    public static string VerdictName(AiFeedbackVerdict verdict) => verdict switch
    {
        AiFeedbackVerdict.Correct => "correct",
        AiFeedbackVerdict.Incorrect => "incorrect",
        _ => "alreadyKnown"
    };

    /// <summary>Phản hồi mới của người dùng ghi đè phản hồi cũ (unique signal_id + user_id).</summary>
    public static AiSignalFeedback ApplyFeedback(AiSignal signal, string userId, AiFeedbackVerdict verdict, string? note, DateTimeOffset now)
    {
        var existing = signal.Feedback.FirstOrDefault(f => f.UserId == userId);
        if (existing is not null)
        {
            existing.Verdict = verdict;
            existing.Note = note;
            existing.CreatedAtUtc = now;
            existing.SyncedAtUtc = null;
            return existing;
        }

        var feedback = new AiSignalFeedback
        {
            Id = Guid.NewGuid(),
            SignalId = signal.Id,
            UserId = userId,
            Verdict = verdict,
            Note = note,
            CreatedAtUtc = now
        };
        signal.Feedback.Add(feedback);
        if (signal.State == AiSignalState.Open) signal.State = AiSignalState.Acknowledged;
        return feedback;
    }
}
