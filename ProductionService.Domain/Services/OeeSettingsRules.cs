using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

public static class OeeSettingsErrorCodes
{
    public const string TargetOutOfRange = "TARGET_OUT_OF_RANGE";
    public const string InvalidThreshold = "INVALID_THRESHOLD";
}

/// <summary>Tham số đang áp dụng cho một máy (sau khi gộp ghi đè máy → mặc định nhà máy → cấu hình).</summary>
public sealed record EffectiveOeeSettings(Guid? StationId, decimal? OeeTarget, int MinorStopThresholdSec, int? DowntimeAlertAfterMin,
    int? UnassignedReasonAlertAfterMin, int FinalizeAfterHours, bool IsDefault, DateTimeOffset? UpdatedAtUtc, string? UpdatedByUserId);

/// <summary>R32 — kiểm và gộp tham số OEE (module-productionservice.md §3.7, PR24).</summary>
public static class OeeSettingsRules
{
    public const int MaxMinorStopThresholdSec = 3600;
    public const int MaxFinalizeAfterHours = 24 * 31;

    public static void Validate(OeeSettings s)
    {
        if (s.OeeTarget is < 0m or > 1m)
            throw new ProductionRuleException(OeeSettingsErrorCodes.TargetOutOfRange, "Mục tiêu OEE phải trong 0..1.");
        if (s.MinorStopThresholdSec is < 0 or > MaxMinorStopThresholdSec)
            throw new ProductionRuleException(OeeSettingsErrorCodes.InvalidThreshold, $"Ngưỡng dừng ngắn phải trong 0..{MaxMinorStopThresholdSec} giây.");
        if (s.DowntimeAlertAfterMin is <= 0 || s.UnassignedReasonAlertAfterMin is <= 0)
            throw new ProductionRuleException(OeeSettingsErrorCodes.InvalidThreshold, "Ngưỡng cảnh báo phải > 0 phút.");
        if (s.FinalizeAfterHours is < 1 or > MaxFinalizeAfterHours)
            throw new ProductionRuleException(OeeSettingsErrorCodes.InvalidThreshold, $"Thời gian chốt phải trong 1..{MaxFinalizeAfterHours} giờ.");
    }

    /// <summary>
    /// Ưu tiên: ghi đè của máy → mặc định nhà máy (dòng StationId = null) → <paramref name="fallback"/> (cấu hình <c>Oee:*</c>).
    /// Ghi đè theo máy thay <b>toàn bộ</b> bộ tham số (form UI gửi đủ trường).
    /// </summary>
    public static EffectiveOeeSettings Resolve(Guid? stationId, IReadOnlyCollection<OeeSettings> rows, OeeSettings fallback)
    {
        var own = stationId is null ? null : rows.FirstOrDefault(r => r.StationId == stationId);
        var chosen = own ?? rows.FirstOrDefault(r => r.StationId is null) ?? fallback;
        return new EffectiveOeeSettings(stationId, chosen.OeeTarget, chosen.MinorStopThresholdSec, chosen.DowntimeAlertAfterMin,
            chosen.UnassignedReasonAlertAfterMin, chosen.FinalizeAfterHours,
            IsDefault: stationId is null ? !rows.Any(r => r.StationId is null) : own is null,
            ReferenceEquals(chosen, fallback) ? null : chosen.UpdatedAtUtc,
            ReferenceEquals(chosen, fallback) ? null : chosen.UpdatedByUserId);
    }
}
