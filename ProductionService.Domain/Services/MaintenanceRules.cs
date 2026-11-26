using System;
using System.Collections.Generic;
using System.Linq;
using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

public static class MaintenanceErrorCodes
{
    public const string AssetCodeTaken = "ASSET_CODE_TAKEN";
    public const string StationAlreadyHasActiveAsset = "STATION_ALREADY_HAS_ACTIVE_ASSET";
    public const string AssetHasOpenOrders = "ASSET_HAS_OPEN_ORDERS";
    public const string CodeTaken = "CODE_TAKEN";
    public const string IntervalRequired = "INTERVAL_REQUIRED";
    public const string NoAssetOnStation = "NO_ASSET_ON_STATION";
    public const string InvalidTransition = "INVALID_TRANSITION";
    public const string ActionRequired = "ACTION_REQUIRED";
    public const string ProductionUnavailable = "PRODUCTION_UNAVAILABLE";
    public const string InvalidRange = "INVALID_RANGE";
    public const string TooManyRows = "TOO_MANY_ROWS";
}

/// <summary>Trạng thái đến hạn của kế hoạch bảo trì.</summary>
public enum MaintenanceDueState
{
    None = 0,
    /// <summary>Còn ≤ LeadDays (Calendar) hoặc đã đủ giờ chạy (RunHours).</summary>
    Due = 1,
    Overdue = 2
}

/// <summary>Chỉ số độ tin cậy (GS12).</summary>
public sealed record ReliabilityResult(int Failures, double? MtbfHours, double? MttrHours, long BreakdownDowntimeSec);

/// <summary>Một lần dừng do hỏng (lấy từ ProductionService PR11).</summary>
public sealed record BreakdownEvent(Guid EventId, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc, double DurationSec);

/// <summary>
/// Quy tắc tài sản và bảo trì (R20a–c, module-gageservice.md §5). Hàm thuần; ném <see cref="MaintenanceRuleException"/> có mã.
/// </summary>
public static class MaintenanceRules
{
    // ── Tài sản (R20a) ──
    public static void ValidateAsset(EquipmentAsset asset, EquipmentAsset? sameCode, EquipmentAsset? activeOnStation)
    {
        if (string.IsNullOrWhiteSpace(asset.AssetCode) || string.IsNullOrWhiteSpace(asset.Name))
            throw new MaintenanceRuleException(MaintenanceErrorCodes.IntervalRequired, "Cần mã và tên tài sản.", 400);
        if (sameCode is not null && sameCode.Id != asset.Id)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.AssetCodeTaken, $"Mã tài sản {asset.AssetCode} đã tồn tại.", 409);
        if (asset.StationId is not null && asset.IsActive && activeOnStation is not null && activeOnStation.Id != asset.Id)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.StationAlreadyHasActiveAsset,
                "Vị trí này đã gắn một tài sản đang hoạt động.");
    }

    public static void EnsureDeletable(bool hasOpenOrders)
    {
        if (hasOpenOrders) throw new MaintenanceRuleException(MaintenanceErrorCodes.AssetHasOpenOrders, "Tài sản còn lệnh bảo trì chưa đóng.");
    }

    // ── Kế hoạch (R20b) ──
    public static void ValidatePlan(MaintenancePlan plan, MaintenancePlan? sameCode)
    {
        if (sameCode is not null && sameCode.Id != plan.Id)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.CodeTaken, $"Mã kế hoạch {plan.Code} đã tồn tại.", 409);
        var ok = plan.TriggerType == MaintenanceTriggerType.Calendar ? plan.IntervalDays > 0 : plan.IntervalRunHours > 0;
        if (!ok) throw new MaintenanceRuleException(MaintenanceErrorCodes.IntervalRequired, "Cần khai chu kỳ theo ngày hoặc theo giờ chạy.");
        if (plan.LeadDays < 0) throw new MaintenanceRuleException(MaintenanceErrorCodes.IntervalRequired, "LeadDays không được âm.");
    }

    /// <summary>Hạn kế tiếp của kế hoạch theo lịch: lần cuối (hoặc mốc tạo) + chu kỳ.</summary>
    public static DateTimeOffset? NextDue(MaintenancePlan plan, DateTimeOffset now)
    {
        if (plan.TriggerType != MaintenanceTriggerType.Calendar || plan.IntervalDays is not { } days || days <= 0) return null;
        var baseline = plan.LastDoneAtUtc ?? (plan.CreatedAtUtc == default ? now : plan.CreatedAtUtc);
        return baseline.AddDays(days);
    }

    /// <summary>
    /// Quy tắc 1: Calendar đến hạn khi còn ≤ <c>LeadDays</c>, quá hạn khi qua <c>NextDueAtUtc</c>.
    /// RunHours đến hạn khi Σ APT từ lần cuối ≥ <c>IntervalRunHours</c>.
    /// </summary>
    public static MaintenanceDueState DueState(MaintenancePlan plan, DateTimeOffset now, double? runHoursSinceLastDone = null)
    {
        if (!plan.IsActive) return MaintenanceDueState.None;
        if (plan.TriggerType == MaintenanceTriggerType.RunHours)
            return plan.IntervalRunHours is { } h and > 0 && runHoursSinceLastDone >= h ? MaintenanceDueState.Due : MaintenanceDueState.None;

        if (plan.NextDueAtUtc is not { } due) return MaintenanceDueState.None;
        if (now >= due) return MaintenanceDueState.Overdue;
        return now >= due.AddDays(-plan.LeadDays) ? MaintenanceDueState.Due : MaintenanceDueState.None;
    }

    // ── Lệnh bảo trì (R20b) ──
    public static string NextOrderNo(DateTimeOffset now, int createdToday) => $"MO-{now:yyyyMMdd}-{createdToday + 1:D4}";

    public static void Start(MaintenanceOrder order, EquipmentAsset asset, DateTimeOffset now)
    {
        if (order.Status != MaintenanceOrderStatus.Open)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidTransition, $"Lệnh đang {order.Status}.");
        order.Status = MaintenanceOrderStatus.InProgress;
        order.StartedAtUtc = now;
        order.UpdatedAtUtc = now;
        // Quy tắc 5: lệnh sửa chữa đang làm → tài sản UnderRepair
        if (order.Type != MaintenanceOrderType.Preventive && asset.Status == AssetStatus.InService)
        {
            asset.Status = AssetStatus.UnderRepair;
            asset.UpdatedAtUtc = now;
        }
    }

    /// <summary>Quy tắc 4: hoàn thành cập nhật <c>LastDoneAtUtc</c> và hạn kế tiếp của kế hoạch.</summary>
    public static void Complete(MaintenanceOrder order, EquipmentAsset asset, MaintenancePlan? plan, string? actionTaken, string? checklistResultJson,
        DateTimeOffset now)
    {
        if (order.Status is not (MaintenanceOrderStatus.Open or MaintenanceOrderStatus.InProgress))
            throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidTransition, $"Lệnh đang {order.Status}.");
        if (string.IsNullOrWhiteSpace(actionTaken))
            throw new MaintenanceRuleException(MaintenanceErrorCodes.ActionRequired, "Cần ghi nội dung đã xử lý.");

        order.Status = MaintenanceOrderStatus.Done;
        order.StartedAtUtc ??= now;
        order.CompletedAtUtc = now;
        order.ActionTaken = actionTaken.Trim();
        order.ChecklistResultJson = checklistResultJson ?? order.ChecklistResultJson;
        order.UpdatedAtUtc = now;

        if (asset.Status == AssetStatus.UnderRepair)
        {
            asset.Status = AssetStatus.InService;
            asset.UpdatedAtUtc = now;
        }
        if (plan is not null)
        {
            plan.LastDoneAtUtc = now;
            plan.NextDueAtUtc = plan.TriggerType == MaintenanceTriggerType.Calendar && plan.IntervalDays is { } d and > 0 ? now.AddDays(d) : null;
            plan.UpdatedAtUtc = now;
        }
    }

    public static void Cancel(MaintenanceOrder order, EquipmentAsset asset, DateTimeOffset now)
    {
        if (order.Status is MaintenanceOrderStatus.Done or MaintenanceOrderStatus.Cancelled)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidTransition, $"Lệnh đang {order.Status}.");
        order.Status = MaintenanceOrderStatus.Cancelled;
        order.UpdatedAtUtc = now;
        if (asset.Status == AssetStatus.UnderRepair)
        {
            asset.Status = AssetStatus.InService;
            asset.UpdatedAtUtc = now;
        }
    }

    // ── MTBF / MTTR (R20c, quy tắc 2) ──
    /// <summary>
    /// MTBF = Σ APT (giờ) / số lần hỏng. MTTR = trung bình (hoàn thành − bắt đầu hỏng) của lệnh Corrective đã xong;
    /// lệnh không gắn sự kiện máy thì tính từ <c>StartedAtUtc</c>.
    /// </summary>
    public static ReliabilityResult Reliability(IReadOnlyList<BreakdownEvent> breakdowns, IReadOnlyList<MaintenanceOrder> correctiveDone, double aptSec)
    {
        var failures = breakdowns.Count;
        var downtime = (long)Math.Round(breakdowns.Sum(b => b.DurationSec));
        double? mtbf = failures > 0 ? Math.Round(aptSec / 3600d / failures, 3) : null;

        var repairs = correctiveDone
            .Where(o => o.CompletedAtUtc is not null)
            .Select(o =>
            {
                var start = o.StateEventId is { } id && breakdowns.FirstOrDefault(b => b.EventId == id) is { } ev ? ev.StartedAtUtc : o.StartedAtUtc;
                return start is null ? (double?)null : (o.CompletedAtUtc!.Value - start.Value).TotalHours;
            })
            .Where(h => h is not null && h >= 0)
            .Select(h => h!.Value)
            .ToList();

        return new ReliabilityResult(failures, mtbf, repairs.Count > 0 ? Math.Round(repairs.Average(), 3) : null, downtime);
    }
}
