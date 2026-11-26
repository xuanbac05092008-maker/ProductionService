namespace ProductionService.Domain.Services;

/// <summary>Một công đoạn cần xếp lịch: máy và thời lượng (phút) đã gồm setup.</summary>
public sealed record ScheduleOperation(int StepNo, Guid? StationId, double DurationMinutes);

/// <summary>Lệnh cần xếp lịch; ưu tiên 1 = cao nhất, cùng ưu tiên xếp theo hạn giao sớm nhất (EDD).</summary>
public sealed record ScheduleJob(Guid OrderId, string OrderNo, int Priority, DateTimeOffset? DueUtc,
    IReadOnlyList<ScheduleOperation> Operations);

public sealed record TimeInterval(DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public double Minutes => (EndUtc - StartUtc).TotalMinutes;
}

/// <summary>Một thanh Gantt: phần công đoạn nằm trọn trong một khoảng máy rảnh (công đoạn có thể vắt qua nhiều ca).</summary>
public sealed record ScheduledSegment(Guid OrderId, string OrderNo, int StepNo, Guid StationId, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public sealed record ScheduledJob(Guid OrderId, string OrderNo, int Priority, DateTimeOffset? DueUtc,
    DateTimeOffset? StartUtc, DateTimeOffset? EndUtc, bool IsLate, string? UnscheduledReason,
    IReadOnlyList<ScheduledSegment> Segments);

/// <summary>
/// R44 — lập lịch hữu hạn năng lực theo ca (forward, preemptive qua ranh giới ca):
/// thời gian rảnh của máy = khung ca CF9 − nghỉ có kế hoạch − khung đã đặt;
/// lệnh xếp theo (Priority, DueUtc); công đoạn sau chỉ bắt đầu khi công đoạn trước xong.
/// Lệnh không đủ năng lực trong chân trời lập lịch được trả về kèm lý do, không chiếm chỗ của lệnh khác.
/// </summary>
public static class FiniteCapacityScheduler
{
    public const string NoOperations = "NO_OPERATIONS";
    public const string StepWithoutStation = "STEP_WITHOUT_STATION";
    public const string NoCapacity = "NO_CAPACITY";

    public static IReadOnlyList<ScheduledJob> Schedule(
        IEnumerable<ScheduleJob> jobs,
        IReadOnlyDictionary<Guid, IReadOnlyList<TimeInterval>> freeTime,
        DateTimeOffset earliestStartUtc)
    {
        var free = freeTime.ToDictionary(kv => kv.Key, kv => Normalize(kv.Value, earliestStartUtc));
        var result = new List<ScheduledJob>();

        foreach (var job in jobs.OrderBy(j => j.Priority).ThenBy(j => j.DueUtc ?? DateTimeOffset.MaxValue).ThenBy(j => j.OrderNo, StringComparer.Ordinal))
        {
            var ops = job.Operations.Where(o => o.DurationMinutes > 0).OrderBy(o => o.StepNo).ToList();
            if (ops.Count == 0)
            {
                result.Add(Unscheduled(job, NoOperations));
                continue;
            }
            var missing = ops.FirstOrDefault(o => o.StationId is null);
            if (missing is not null)
            {
                result.Add(Unscheduled(job, $"{StepWithoutStation}:{missing.StepNo}"));
                continue;
            }

            // Thử trên bản sao; chỉ ghi nhận khi toàn bộ công đoạn đều xếp được.
            var trial = ops.Select(o => o.StationId!.Value).Distinct().ToDictionary(id => id,
                id => free.TryGetValue(id, out var list) ? new List<TimeInterval>(list) : new List<TimeInterval>());
            var segments = new List<ScheduledSegment>();
            var cursor = earliestStartUtc;
            string? failure = null;

            foreach (var op in ops)
            {
                var allocated = Allocate(trial[op.StationId!.Value], cursor, op.DurationMinutes);
                if (allocated is null)
                {
                    failure = $"{NoCapacity}:{op.StepNo}";
                    break;
                }
                segments.AddRange(allocated.Select(a => new ScheduledSegment(job.OrderId, job.OrderNo, op.StepNo, op.StationId.Value, a.StartUtc, a.EndUtc)));
                cursor = allocated[^1].EndUtc;
            }

            if (failure is not null)
            {
                result.Add(Unscheduled(job, failure));
                continue;
            }

            foreach (var (stationId, list) in trial) free[stationId] = list;
            var end = segments[^1].EndUtc;
            result.Add(new ScheduledJob(job.OrderId, job.OrderNo, job.Priority, job.DueUtc, segments[0].StartUtc, end,
                job.DueUtc.HasValue && end > job.DueUtc.Value, null, segments));
        }

        return result;
    }

    /// <summary>Khoảng làm việc từ khung ca: trừ các nghỉ có kế hoạch.</summary>
    public static IReadOnlyList<TimeInterval> FromShiftWindows(IEnumerable<ShiftWindow> windows)
    {
        var intervals = new List<TimeInterval>();
        foreach (var w in windows)
        {
            var planned = w.Breaks.Where(b => b.IsPlannedDowntime).Select(b => new TimeInterval(b.StartUtc, b.EndUtc));
            intervals.AddRange(Subtract(new[] { new TimeInterval(w.StartUtc, w.EndUtc) }, planned));
        }
        return Normalize(intervals, DateTimeOffset.MinValue);
    }

    /// <summary><paramref name="source"/> − <paramref name="busy"/> (các khoảng đã đặt).</summary>
    public static IReadOnlyList<TimeInterval> Subtract(IEnumerable<TimeInterval> source, IEnumerable<TimeInterval> busy)
    {
        var busyList = busy.Where(b => b.EndUtc > b.StartUtc).OrderBy(b => b.StartUtc).ToList();
        var result = new List<TimeInterval>();
        foreach (var interval in source)
        {
            var start = interval.StartUtc;
            foreach (var b in busyList)
            {
                if (b.EndUtc <= start || b.StartUtc >= interval.EndUtc) continue;
                if (b.StartUtc > start) result.Add(new TimeInterval(start, b.StartUtc));
                if (b.EndUtc > start) start = b.EndUtc;
            }
            if (start < interval.EndUtc) result.Add(new TimeInterval(start, interval.EndUtc));
        }
        return result;
    }

    public static IReadOnlyList<TimeInterval> Clip(IEnumerable<TimeInterval> source, DateTimeOffset fromUtc, DateTimeOffset toUtc)
        => source
            .Select(i => new TimeInterval(i.StartUtc < fromUtc ? fromUtc : i.StartUtc, i.EndUtc > toUtc ? toUtc : i.EndUtc))
            .Where(i => i.EndUtc > i.StartUtc)
            .ToList();

    /// <summary>Cấp <paramref name="minutes"/> phút từ <paramref name="from"/> trên danh sách rảnh (đã sắp xếp); cắt phần đã dùng.</summary>
    private static List<TimeInterval>? Allocate(List<TimeInterval> free, DateTimeOffset from, double minutes)
    {
        var remaining = minutes;
        var used = new List<TimeInterval>();
        var cursor = from;
        foreach (var interval in free)
        {
            if (interval.EndUtc <= cursor) continue;
            var start = interval.StartUtc > cursor ? interval.StartUtc : cursor;
            var available = (interval.EndUtc - start).TotalMinutes;
            if (available <= 0) continue;
            var take = Math.Min(available, remaining);
            var end = start.AddMinutes(take);
            used.Add(new TimeInterval(start, end));
            remaining -= take;
            cursor = end;
            if (remaining <= 1e-9) break;
        }
        if (remaining > 1e-9) return null;

        var rest = Subtract(free, used);
        free.Clear();
        free.AddRange(rest);
        return used;
    }

    private static List<TimeInterval> Normalize(IEnumerable<TimeInterval> source, DateTimeOffset notBefore)
    {
        var merged = new List<TimeInterval>();
        foreach (var i in source.Where(i => i.EndUtc > notBefore && i.EndUtc > i.StartUtc).OrderBy(i => i.StartUtc))
        {
            var s = i.StartUtc < notBefore ? notBefore : i.StartUtc;
            if (merged.Count > 0 && s <= merged[^1].EndUtc)
            {
                if (i.EndUtc > merged[^1].EndUtc) merged[^1] = merged[^1] with { EndUtc = i.EndUtc };
            }
            else merged.Add(new TimeInterval(s, i.EndUtc));
        }
        return merged;
    }

    private static ScheduledJob Unscheduled(ScheduleJob job, string reason)
        => new(job.OrderId, job.OrderNo, job.Priority, job.DueUtc, null, null, false, reason, Array.Empty<ScheduledSegment>());
}
