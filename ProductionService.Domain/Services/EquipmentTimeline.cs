using System.Security.Cryptography;
using System.Text;
using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

/// <summary>
/// Lý do dừng hệ thống của ConfigService. Id cố định theo mã (khớp <c>LossReasonRules.DeterministicGuid</c> ở ConfigService)
/// để ProductionService gán mặc định không cần gọi mạng.
/// </summary>
public static class SystemLossReasons
{
    public static readonly Guid Unassigned = Id("UNASSIGNED");
    public static readonly Guid Offline = Id("OFFLINE");
    public static readonly Guid MinorStop = Id("MINOR_STOP");

    public static Guid Id(string code) => new(MD5.HashData(Encoding.UTF8.GetBytes("loss_reason:" + code)));
}

/// <summary>Nhóm tổn thất của ConfigService (số nguyên giống enum <c>LossCategory</c>).</summary>
public enum LossCategory
{
    PlannedStop = 0,
    Breakdown = 1,
    SetupAdjustment = 2,
    MinorStop = 3,
    ReducedSpeed = 4,
    StartupReject = 5,
    ProductionReject = 6
}

public static class ProductionErrorCodes
{
    public const string ReasonCategoryNotAllowed = "REASON_CATEGORY_NOT_ALLOWED_FOR_STATE";
    public const string EventFinalized = "EVENT_FINALIZED";
    public const string SplitOutsideEvent = "SPLIT_OUTSIDE_EVENT";
    public const string OverlapAutoEvent = "OVERLAP_AUTO_EVENT";
    public const string ReasonNotManual = "REASON_NOT_MANUAL";
    public const string RejectGreaterThanTotal = "REJECT_GT_TOTAL";
    public const string InvalidRange = "INVALID_RANGE";
}

/// <summary>Kết quả áp một thay đổi lên dòng thời gian của một máy.</summary>
public sealed record TimelineChange(IReadOnlyList<EquipmentStateEvent> Updated, IReadOnlyList<EquipmentStateEvent> Added)
{
    public static readonly TimelineChange None = new(Array.Empty<EquipmentStateEvent>(), Array.Empty<EquipmentStateEvent>());
    public bool IsEmpty => Updated.Count == 0 && Added.Count == 0;
}

/// <summary>
/// Dòng thời gian trạng thái máy (R13, module-productionservice.md §5 quy tắc 1–5). Hàm thuần trên danh sách event của một máy.
/// </summary>
public static class EquipmentTimeline
{
    public static bool RequiresReason(EquipmentState s) => s is EquipmentState.Down or EquipmentState.Setup
        or EquipmentState.PlannedStop or EquipmentState.Offline or EquipmentState.Idle;

    public static Guid? DefaultReason(EquipmentState s) => s switch
    {
        EquipmentState.Offline => SystemLossReasons.Offline,
        EquipmentState.Running => null,
        _ => SystemLossReasons.Unassigned
    };

    /// <summary>PR13 — nhóm tổn thất được phép theo trạng thái.</summary>
    public static bool IsCategoryAllowed(EquipmentState state, LossCategory category) => state switch
    {
        EquipmentState.Down or EquipmentState.Offline or EquipmentState.Idle =>
            category is LossCategory.Breakdown or LossCategory.MinorStop or LossCategory.PlannedStop,
        EquipmentState.Setup => category is LossCategory.SetupAdjustment or LossCategory.PlannedStop,
        EquipmentState.PlannedStop => category is LossCategory.PlannedStop,
        _ => false
    };

    /// <summary>
    /// Quy tắc 2: đổi trạng thái tại <paramref name="at"/>. Event chứa thời điểm bị cắt; event mới kéo tới hết khoảng cũ
    /// (message trễ chèn đúng vị trí, không chồng lấn). Idempotent theo <paramref name="messageId"/>.
    /// Quy tắc 3: event Down đóng lại ngắn hơn ngưỡng mà còn UNASSIGNED thì gán MINOR_STOP.
    /// </summary>
    /// <param name="events">Các event của máy, có thể chưa sắp xếp; object được sửa tại chỗ.</param>
    public static TimelineChange ApplyStateChange(List<EquipmentStateEvent> events, Guid stationId, EquipmentState state,
        DateTimeOffset at, Guid? messageId, EquipmentEventSource source, int minorStopThresholdSec, DateTimeOffset now, Guid? productionOrderId = null)
    {
        if (messageId is { } mid && events.Any(e => e.SourceMessageId == mid)) return TimelineChange.None;

        var ordered = events.OrderBy(e => e.StartedAtUtc).ToList();
        var container = ordered.FirstOrDefault(e => e.Contains(at));
        var updated = new List<EquipmentStateEvent>();

        if (container is not null && container.State == state) return TimelineChange.None;

        DateTimeOffset? newEnd;
        if (container is null)
        {
            // Trước event đầu tiên (hoặc chưa có event): kéo tới event kế tiếp
            newEnd = ordered.FirstOrDefault(e => e.StartedAtUtc > at)?.StartedAtUtc;
        }
        else if (container.StartedAtUtc == at)
        {
            // Cùng thời điểm bắt đầu: thay trạng thái của event đó
            container.State = state;
            container.LossReasonId = DefaultReason(state);
            container.SourceMessageId ??= messageId;
            updated.Add(container);
            return new TimelineChange(updated, Array.Empty<EquipmentStateEvent>());
        }
        else
        {
            newEnd = container.EndedAtUtc;
            container.EndedAtUtc = at;
            ApplyMinorStop(container, minorStopThresholdSec);
            updated.Add(container);
        }

        var added = new EquipmentStateEvent
        {
            Id = Guid.NewGuid(),
            StationId = stationId,
            State = state,
            StartedAtUtc = at,
            EndedAtUtc = newEnd,
            LossReasonId = DefaultReason(state),
            Source = source,
            SourceMessageId = messageId,
            ProductionOrderId = productionOrderId,
            CreatedAtUtc = now
        };
        if (added.EndedAtUtc is not null) ApplyMinorStop(added, minorStopThresholdSec);
        events.Add(added);
        return new TimelineChange(updated, new[] { added });
    }

    /// <summary>PR14 — tách event tại <paramref name="at"/> (hai nửa giữ trạng thái và lý do).</summary>
    public static EquipmentStateEvent Split(EquipmentStateEvent e, DateTimeOffset at, DateTimeOffset now)
    {
        if (!(e.StartedAtUtc < at && (e.EndedAtUtc is null || at < e.EndedAtUtc)))
            throw new ProductionRuleException(ProductionErrorCodes.SplitOutsideEvent, "Split time must be strictly inside the event.");
        var second = new EquipmentStateEvent
        {
            Id = Guid.NewGuid(), StationId = e.StationId, State = e.State, StartedAtUtc = at, EndedAtUtc = e.EndedAtUtc,
            LossReasonId = e.LossReasonId, Source = EquipmentEventSource.Split, ProductionOrderId = e.ProductionOrderId,
            Note = e.Note, CreatedAtUtc = now
        };
        e.EndedAtUtc = at;
        return second;
    }

    /// <summary>PR15 — event nhập tay không được chồng lấn event tự động.</summary>
    public static bool OverlapsAuto(IEnumerable<EquipmentStateEvent> events, DateTimeOffset start, DateTimeOffset end)
        => events.Any(e => e.Source != EquipmentEventSource.Manual && e.StartedAtUtc < end && (e.EndedAtUtc ?? DateTimeOffset.MaxValue) > start);

    public static void ApplyMinorStop(EquipmentStateEvent e, int thresholdSec)
    {
        if (e.State == EquipmentState.Down && e.LossReasonId == SystemLossReasons.Unassigned
            && e.DurationSec is { } d && d < thresholdSec)
            e.LossReasonId = SystemLossReasons.MinorStop;
    }

    /// <summary>Quy tắc 11: sau FinalizeAfterHours kể từ khi event kết thúc thì không sửa (trừ Oee.Config).</summary>
    public static bool IsFinalized(EquipmentStateEvent e, DateTimeOffset now, int finalizeAfterHours)
        => e.EndedAtUtc is { } end && now - end >= TimeSpan.FromHours(finalizeAfterHours);
}

/// <summary>Quy tắc 4 — theo dõi connector mất kết nối; quá 60 s thì mở Offline.</summary>
public sealed class OfflineTracker
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private readonly Dictionary<string, DateTimeOffset> _pending = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public static bool IsConnectedStatus(string status)
        => status.Equals("Connected", StringComparison.OrdinalIgnoreCase) || status.Equals("Polling", StringComparison.OrdinalIgnoreCase);

    /// <returns>true khi trạng thái là đã kết nối (cần đóng event Offline nếu có).</returns>
    public bool Observe(string machineCode, string status, DateTimeOffset at)
    {
        lock (_lock)
        {
            if (IsConnectedStatus(status))
            {
                _pending.Remove(machineCode);
                return true;
            }
            _pending.TryAdd(machineCode, at);
            return false;
        }
    }

    /// <summary>Các máy đã mất kết nối quá 60 s — trả về và xóa khỏi danh sách chờ.</summary>
    public IReadOnlyList<(string MachineCode, DateTimeOffset Since)> DueOffline(DateTimeOffset now)
    {
        lock (_lock)
        {
            var due = _pending.Where(p => now - p.Value >= Grace).Select(p => (p.Key, p.Value)).ToList();
            foreach (var d in due) _pending.Remove(d.Key);
            return due;
        }
    }
}
