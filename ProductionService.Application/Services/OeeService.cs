using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

public sealed record OeeSummaryDto(Guid SubjectId, string? SubjectCode, string SubjectName, string Level, decimal? Availability, decimal? Effectiveness,
    decimal? QualityRatio, decimal? Oee, decimal? Target, int PbtSec, int AptSec, int AdotSec, int AustSec, decimal ProducedQty, decimal GoodQty,
    decimal DataCoverage, bool EffectivenessOver100, decimal MissingPriQty);

public sealed record OeeTrendPointDto(DateTimeOffset BucketStart, decimal? Availability, decimal? Effectiveness, decimal? QualityRatio, decimal? Oee);

/// <summary>PR22 — một cột Pareto.</summary>
public sealed record OeeLossDto(string Key, string Label, string? LossCategory, int DurationSec, int Occurrences, decimal PctOfPbt);

/// <summary>PR23 — máy nghẽn trong line (xếp theo thời gian tổn thất không kế hoạch ADOT + AUST).</summary>
public sealed record OeeBottleneckDto(Guid StationId, string? StationCode, decimal? Oee, int AptSec, int AdotSec, int AustSec, string? TopLossReason, int Rank);

public sealed record OeeRecalculateRequest(Guid? StationId, DateTimeOffset From, DateTimeOffset To);

public sealed record OeeRecalculateResponse(Guid JobId, int ShiftsQueued);

/// <summary>Điểm chuỗi PR25 — khóa khớp <c>collector._to_point</c> của AIService.</summary>
public sealed record OeeSeriesPoint(DateTimeOffset Ts, string MetricCode, string SubjectKind, Guid SubjectId, decimal Value, int SampleN,
    IReadOnlyDictionary<string, string> Dims);

public sealed record OeeSeriesResponse(IReadOnlyList<OeeSeriesPoint> Series);

/// <summary>Một khung cần tính (job nền, PR21).</summary>
public sealed record OeeCalcJob(Guid JobId, Guid StationId, ShiftWindow Window, bool Force);

/// <summary>Hàng đợi tính lại (singleton) cho PR21; worker nền đọc và tính.</summary>
public sealed class OeeRecalcQueue
{
    private readonly Channel<OeeCalcJob> _channel = Channel.CreateUnbounded<OeeCalcJob>();
    public ChannelReader<OeeCalcJob> Reader => _channel.Reader;
    public void Enqueue(OeeCalcJob job) => _channel.Writer.TryWrite(job);
}

public static class OeeErrorCodes
{
    public const string RangeTooLarge = "RANGE_TOO_LARGE";
    public const string InvalidRange = "INVALID_RANGE";
    public const string InvalidMetric = "INVALID_METRIC";
    public const string InvalidWindow = "INVALID_WINDOW";
    public const string InvalidLevel = "INVALID_LEVEL";
    public const string InvalidBucket = "INVALID_BUCKET";
    public const string InvalidGroupBy = "INVALID_GROUP_BY";
}

/// <summary>
/// R16 — tính và truy vấn OEE (ISO 22400-2): tính theo máy × ca (<see cref="OeeCalculator"/>), job 5 phút cho ca chưa chốt,
/// PR18 summary, PR19 trend, PR20 results, PR21 recalculate, PR25 series (kể cả chế độ collector).
/// </summary>
public class OeeService
{
    public static readonly string[] Metrics = { "oee", "availability", "effectiveness", "quality", "downtime_min", "produced_qty", "planned_qty", "reject_rate" };
    public static readonly IReadOnlyDictionary<string, TimeSpan> CollectorWindows = new Dictionary<string, TimeSpan>
    {
        ["5m"] = TimeSpan.FromMinutes(5), ["10m"] = TimeSpan.FromMinutes(10), ["15m"] = TimeSpan.FromMinutes(15),
        ["30m"] = TimeSpan.FromMinutes(30), ["60m"] = TimeSpan.FromMinutes(60)
    };
    public const int MaxSummaryDays = 366;
    public const int MaxRecalcDays = 93;
    public const int MaxHourBucketDays = 7;
    /// <summary>PR22/PR23 tính tại chỗ theo ca → giới hạn khoảng.</summary>
    public const int MaxLossDays = 93;

    private readonly IOeeMasterDirectory _master;
    private readonly IOeeResultRepository _results;
    private readonly IEquipmentStateRepository _events;
    private readonly IProductionCountRepository _counts;
    private readonly IWorkOrderExecutionRepository _execution;
    private readonly IProductionOrderRepository _orders;
    private readonly ILossReasonDirectory _reasons;
    private readonly IOeeSettingsProvider _settings;
    private readonly OeeRecalcQueue _queue;
    private readonly TimeProvider _time;
    private readonly ILogger<OeeService> _logger;

    public OeeService(IOeeMasterDirectory master, IOeeResultRepository results, IEquipmentStateRepository events, IProductionCountRepository counts,
        IWorkOrderExecutionRepository execution, IProductionOrderRepository orders, ILossReasonDirectory reasons, IOeeSettingsProvider settings,
        OeeRecalcQueue queue, TimeProvider time, ILogger<OeeService> logger)
    {
        _master = master;
        _results = results;
        _events = events;
        _counts = counts;
        _execution = execution;
        _orders = orders;
        _reasons = reasons;
        _settings = settings;
        _queue = queue;
        _time = time;
        _logger = logger;
    }

    // ── Tính ─────────────────────────────────────────────────────────

    /// <summary>Tính một máy trên một khung (ca đầy đủ hoặc khung đã cắt) — không lưu.</summary>
    public async Task<OeeCalculation> CalculateAsync(Guid stationId, ShiftWindow window, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var events = await _events.QueryAsync(stationId, window.StartUtc, window.EndUtc, null, false, ct);
        var counts = (await _counts.QueryAsync(stationId, window.StartUtc, window.EndUtc, ct)).Where(c => c.Source == ProductionCountSource.Auto).ToList();
        var reports = await _execution.GetStationReportsAsync(stationId, window.StartUtc, window.EndUtc, ct);

        var planned = new Dictionary<Guid, bool>();
        foreach (var id in events.Where(e => e.LossReasonId is not null).Select(e => e.LossReasonId!.Value).Distinct())
        {
            var info = await _reasons.GetAsync(id, ct);
            planned[id] = info is not null && (info.IsPlanned || info.Category == LossCategory.PlannedStop);
        }

        var pri = new Dictionary<Guid, decimal?>();
        foreach (var orderId in counts.Select(c => c.ProductionOrderId).Concat(reports.Select(r => (Guid?)r.ProductionOrderId))
                     .Where(o => o is not null).Select(o => o!.Value).Distinct())
        {
            var order = await _orders.GetByIdAsync(orderId.ToString("D"), ct);
            pri[orderId] = order is null ? null : await _master.GetPriSecAsync(stationId, order.PartId, window.ShiftDate, ct);
        }

        var settings = await _settings.GetEffectiveAsync(stationId, ct);
        return OeeCalculator.Calculate(new OeeInput
        {
            StationId = stationId,
            Window = window,
            Events = events,
            AutoCounts = counts,
            Reports = reports,
            IsPlannedReason = r => r is { } g && planned.TryGetValue(g, out var p) && p,
            PriSecForOrder = o => o is { } g && pri.TryGetValue(g, out var v) ? v : null,
            NowUtc = now,
            FinalizeAfterHours = settings.FinalizeAfterHours
        });
    }

    /// <summary>Tính và lưu một ca (bỏ qua ca đã chốt).</summary>
    public async Task<bool> CalculateAndStoreAsync(Guid stationId, ShiftWindow window, bool force = false, CancellationToken ct = default)
    {
        var calc = await CalculateAsync(stationId, window, ct);
        if (calc.Warnings.Count > 0)
            _logger.LogInformation("[R16] OEE {Station} {Date} {Shift}: {Warnings}", stationId, window.ShiftDate, window.ShiftCode, string.Join(",", calc.Warnings));
        return await _results.UpsertAsync(calc.Result, force, ct);
    }

    /// <summary>Quy tắc 11 — job 5 phút: tính các ca chưa chốt (đang chạy hoặc kết thúc trong FinalizeAfterHours) của mọi máy theo dõi OEE.</summary>
    public async Task<int> RecalculateOpenShiftsAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var done = 0;
        foreach (var station in (await _master.GetStationsAsync(ct)).Where(s => s.IsOeeTracked))
        {
            var finalizeHours = (await _settings.GetEffectiveAsync(station.Id, ct)).FinalizeAfterHours;
            var from = today.AddDays(-(int)Math.Ceiling(finalizeHours / 24.0) - 1);
            foreach (var w in await _master.GetPlannedWindowsAsync(station.Id, from, today.AddDays(1), ct))
            {
                if (w.StartUtc > now || now >= w.EndUtc.AddHours(finalizeHours) + TimeSpan.FromMinutes(10)) continue;
                try
                {
                    if (await CalculateAndStoreAsync(station.Id, w, ct: ct)) done++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "[R16] Lỗi tính OEE {Station} {Date} {Shift}", station.Id, w.ShiftDate, w.ShiftCode);
                }
            }
        }
        return done;
    }

    /// <summary>PR21 — đưa các ca trong khoảng vào hàng đợi (≤ 93 ngày); tính lại cả ca đã chốt (quyền Oee.Config).</summary>
    public async Task<OeeRecalculateResponse> QueueRecalculateAsync(OeeRecalculateRequest request, CancellationToken ct = default)
    {
        ValidateRange(request.From, request.To, MaxRecalcDays, OeeErrorCodes.RangeTooLarge, status: 422);
        var stations = request.StationId is { } id
            ? new[] { id }
            : (await _master.GetStationsAsync(ct)).Where(s => s.IsOeeTracked).Select(s => s.Id).ToArray();
        var jobId = Guid.NewGuid();
        var queued = 0;
        foreach (var station in stations)
            foreach (var w in await WindowsAsync(station, request.From, request.To, ct))
            {
                _queue.Enqueue(new OeeCalcJob(jobId, station, w, Force: true));
                queued++;
            }
        return new OeeRecalculateResponse(jobId, queued);
    }

    // ── Truy vấn ────────────────────────────────────────────────────

    /// <summary>PR20 — kết quả chi tiết theo máy × ca.</summary>
    public async Task<IReadOnlyList<OeeResult>> ResultsAsync(Guid? stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        ValidateRange(from, to, MaxSummaryDays, OeeErrorCodes.RangeTooLarge);
        return await _results.QueryAsync(stationId is { } s ? new[] { s } : null, from, to, ct);
    }

    /// <summary>PR18 — gộp theo cấp (tổng phần tử rồi mới chia).</summary>
    public async Task<IReadOnlyList<OeeSummaryDto>> SummaryAsync(DateTimeOffset from, DateTimeOffset to, string level, Guid? parentId, CancellationToken ct = default)
    {
        ValidateRange(from, to, MaxSummaryDays, OeeErrorCodes.RangeTooLarge);
        var lvl = ParseLevel(level);
        var tree = await _master.GetStationsAsync(ct);
        var byId = tree.ToDictionary(s => s.Id);
        var stations = TrackedUnder(tree, parentId);
        var results = await _results.QueryAsync(stations.Select(s => s.Id).ToList(), from, to, ct);

        var groups = results.GroupBy(r => lvl == EquipmentLevel.WorkCenter ? r.StationId : AncestorAt(byId, r.StationId, lvl))
            .Where(g => g.Key != Guid.Empty);
        var output = new List<OeeSummaryDto>();
        foreach (var g in groups)
        {
            var total = OeeCalculator.Aggregate(g);
            byId.TryGetValue(g.Key, out var subject);
            decimal? target = null;
            if (lvl == EquipmentLevel.WorkCenter) target = (await _settings.GetEffectiveAsync(g.Key, ct)).OeeTarget;
            else target = (await _settings.GetEffectiveAsync(null, ct)).OeeTarget;
            output.Add(new OeeSummaryDto(g.Key, subject?.Code, subject?.Name ?? g.Key.ToString(), LevelName(lvl), total.Availability,
                total.Effectiveness, total.QualityRatio, total.Oee, target, total.PbtSec, total.AptSec, total.AdotSec, total.AustSec,
                total.ProducedQty, total.GoodQty, total.DataCoverage, total.EffectivenessOver100, total.MissingPriQty));
        }
        return output.OrderBy(o => o.SubjectCode ?? o.SubjectName).ToList();
    }

    /// <summary>PR19 — xu hướng theo bucket Shift|Day|Week|Month.</summary>
    public async Task<IReadOnlyList<OeeTrendPointDto>> TrendAsync(Guid? stationId, Guid? parentId, DateTimeOffset from, DateTimeOffset to, string bucket,
        CancellationToken ct = default)
    {
        ValidateRange(from, to, MaxSummaryDays, OeeErrorCodes.RangeTooLarge);
        IReadOnlyCollection<Guid> ids = stationId is { } s ? new[] { s } : TrackedUnder(await _master.GetStationsAsync(ct), parentId).Select(x => x.Id).ToList();
        var results = await _results.QueryAsync(ids, from, to, ct);
        Func<OeeResult, DateTimeOffset> key = bucket.ToLowerInvariant() switch
        {
            "shift" => r => r.PeriodStartUtc,
            "day" => r => Day(r.ShiftDate),
            "week" => r => Day(r.ShiftDate.AddDays(-(((int)r.ShiftDate.DayOfWeek + 6) % 7))),
            "month" => r => Day(new DateOnly(r.ShiftDate.Year, r.ShiftDate.Month, 1)),
            _ => throw new ProductionRuleException(OeeErrorCodes.InvalidBucket, "bucket phải là Shift|Day|Week|Month.", 400)
        };
        return results.GroupBy(key).OrderBy(g => g.Key).Select(g =>
        {
            var t = OeeCalculator.Aggregate(g);
            return new OeeTrendPointDto(g.Key, t.Availability, t.Effectiveness, t.QualityRatio, t.Oee);
        }).ToList();
    }

    /// <summary>
    /// PR25 — chuỗi cho AIService. <paramref name="window"/> có giá trị = chế độ collector: mọi metric của mọi máy
    /// <c>isOeeTracked</c> trên cửa sổ vừa kết thúc, <c>ts</c> = đầu cửa sổ.
    /// </summary>
    public async Task<OeeSeriesResponse> SeriesAsync(string? metric, DateTimeOffset? from, DateTimeOffset? to, string? bucket, Guid? stationId,
        string? window, CancellationToken ct = default)
    {
        if (window is not null)
        {
            if (!CollectorWindows.TryGetValue(window, out var span))
                throw new ProductionRuleException(OeeErrorCodes.InvalidWindow, "window phải là 5m|10m|15m|30m|60m.", 400);
            var end = Floor(_time.GetUtcNow(), span);
            var start = end - span;
            var points = new List<OeeSeriesPoint>();
            foreach (var st in (await _master.GetStationsAsync(ct)).Where(s => s.IsOeeTracked))
                points.AddRange(await PointsAsync(st.Id, start, end, Metrics, null, ct));
            return new OeeSeriesResponse(points);
        }

        if (metric is null || !Metrics.Contains(metric))
            throw new ProductionRuleException(OeeErrorCodes.InvalidMetric, $"metric phải là {string.Join("|", Metrics)}.", 400);
        if (from is null || to is null) throw new ProductionRuleException(OeeErrorCodes.InvalidRange, "Cần from và to.", 400);
        ValidateRange(from.Value, to.Value, MaxSummaryDays, OeeErrorCodes.RangeTooLarge);

        IReadOnlyCollection<Guid> ids = stationId is { } one ? new[] { one }
            : (await _master.GetStationsAsync(ct)).Where(s => s.IsOeeTracked).Select(s => s.Id).ToList();
        var series = new List<OeeSeriesPoint>();
        switch ((bucket ?? "Shift").ToLowerInvariant())
        {
            case "hour":
                ValidateRange(from.Value, to.Value, MaxHourBucketDays, OeeErrorCodes.RangeTooLarge);
                foreach (var id in ids)
                    for (var t = Floor(from.Value, TimeSpan.FromHours(1)); t < to.Value; t = t.AddHours(1))
                        series.AddRange(await PointsAsync(id, t, t.AddHours(1), new[] { metric }, null, ct));
                break;
            case "shift":
                foreach (var r in await _results.QueryAsync(ids, from.Value, to.Value, ct))
                    series.AddRange(ToPoints(r.StationId, r.PeriodStartUtc, r, new[] { metric }, 1, r.ShiftCode,
                        metric == "planned_qty" ? await PlannedQtyAsync(r.StationId, r.PeriodStartUtc, r.PeriodEndUtc, ct) : 0));
                break;
            case "day":
                foreach (var g in (await _results.QueryAsync(ids, from.Value, to.Value, ct)).GroupBy(r => (r.StationId, r.ShiftDate)))
                {
                    var total = OeeCalculator.Aggregate(g);
                    var dayStart = Day(g.Key.ShiftDate);
                    series.AddRange(ToPoints(g.Key.StationId, dayStart, total, new[] { metric }, g.Count(), null,
                        metric == "planned_qty" ? await PlannedQtyAsync(g.Key.StationId, dayStart, dayStart.AddDays(1), ct) : 0));
                }
                break;
            default:
                throw new ProductionRuleException(OeeErrorCodes.InvalidBucket, "bucket phải là Hour|Shift|Day.", 400);
        }
        return new OeeSeriesResponse(series.OrderBy(p => p.Ts).ThenBy(p => p.SubjectId).ToList());
    }

    // ── Tổn thất (R18) ──────────────────────────────────────────────

    /// <summary>
    /// PR22 — Pareto tổn thất (giảm dần). Tính cùng cách cắt với phần tử OEE, nên với <c>groupBy=Category</c>
    /// Σ durationSec = Σ(PDOT + ADOT + AUST) của kỳ. Giờ nghỉ kế hoạch thuộc nhóm PlannedStop.
    /// </summary>
    public async Task<IReadOnlyList<OeeLossDto>> LossesAsync(DateTimeOffset from, DateTimeOffset to, Guid? stationId, Guid? parentId, string groupBy,
        CancellationToken ct = default)
    {
        var mode = groupBy.ToLowerInvariant();
        if (mode is not ("category" or "reason" or "station"))
            throw new ProductionRuleException(OeeErrorCodes.InvalidGroupBy, "groupBy phải là Category|Reason|Station.", 400);
        var (stations, data) = await CollectLossesAsync(from, to, stationId, parentId, ct);
        var pbt = data.Sum(d => d.Total.PbtSec);
        var reasons = await ReasonInfoAsync(data.SelectMany(d => d.Losses), ct);

        var rows = data.SelectMany(d => d.Losses.Select(l => (Station: d.StationId, Loss: l))).GroupBy(x => mode switch
        {
            "category" => Category(x.Loss, reasons).ToString(),
            "reason" => x.Loss.EventId is null ? "PLANNED_BREAK" : (x.Loss.LossReasonId?.ToString("D") ?? "NONE"),
            _ => x.Station.ToString("D")
        }).Select(g =>
        {
            var first = g.First();
            string label;
            string? category = null;
            if (mode == "category")
            {
                label = g.Key;
                category = g.Key;
            }
            else if (mode == "reason")
            {
                var info = first.Loss.LossReasonId is { } rid && reasons.TryGetValue(rid, out var i) ? i : null;
                label = first.Loss.EventId is null ? "Nghỉ theo kế hoạch" : info?.Name ?? info?.Code ?? first.Loss.State?.ToString() ?? g.Key;
                category = Category(first.Loss, reasons).ToString();
            }
            else label = stations.TryGetValue(first.Station, out var st) ? st.Code ?? st.Name : g.Key;

            var sec = g.Sum(x => x.Loss.DurationSec);
            return new OeeLossDto(g.Key, label, category, sec, g.Count(), pbt > 0 ? Math.Round((decimal)sec / pbt, 4) : 0m);
        });
        return rows.OrderByDescending(r => r.DurationSec).ToList();
    }

    /// <summary>PR23 — xếp hạng máy theo tổn thất không kế hoạch (ADOT + AUST) giảm dần; hòa thì OEE thấp hơn đứng trước.</summary>
    public async Task<IReadOnlyList<OeeBottleneckDto>> BottlenecksAsync(Guid? parentId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var (stations, data) = await CollectLossesAsync(from, to, null, parentId, ct);
        var reasons = await ReasonInfoAsync(data.SelectMany(d => d.Losses), ct);
        return data
            .OrderByDescending(d => d.Total.AdotSec + d.Total.AustSec).ThenBy(d => d.Total.Oee ?? decimal.MaxValue)
            .Select((d, i) =>
            {
                var top = d.Losses.Where(l => l.Kind != LossKind.Planned)
                    .GroupBy(l => l.LossReasonId).OrderByDescending(g => g.Sum(l => l.DurationSec)).FirstOrDefault();
                var topName = top?.Key is { } rid && reasons.TryGetValue(rid, out var info) ? info.Name ?? info.Code : top?.First().State?.ToString();
                stations.TryGetValue(d.StationId, out var st);
                return new OeeBottleneckDto(d.StationId, st?.Code, d.Total.Oee, d.Total.AptSec, d.Total.AdotSec, d.Total.AustSec, topName, i + 1);
            }).ToList();
    }

    private sealed record StationLosses(Guid StationId, OeeResult Total, IReadOnlyList<LossSlice> Losses);

    /// <summary>Kết quả tính tại chỗ của một máy trên một khung ca (đã cắt theo khoảng).</summary>
    public sealed record WindowCalculation(Guid StationId, ShiftWindow Window, OeeCalculation Calc);

    /// <summary>Tính tại chỗ mọi khung ca giao với [from, to) của các máy (R18 tổn thất, R19 báo cáo downtime).</summary>
    public async Task<IReadOnlyList<WindowCalculation>> CalculateRangeAsync(IEnumerable<Guid> stationIds, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default)
    {
        var list = new List<WindowCalculation>();
        foreach (var id in stationIds)
            foreach (var w in await WindowsAsync(id, from, to, ct))
                if (w.Clip(from, to) is { } clipped) list.Add(new WindowCalculation(id, w, await CalculateAsync(id, clipped, ct)));
        return list;
    }

    private async Task<(Dictionary<Guid, StationInfo> Stations, List<StationLosses> Data)> CollectLossesAsync(DateTimeOffset from, DateTimeOffset to,
        Guid? stationId, Guid? parentId, CancellationToken ct)
    {
        ValidateRange(from, to, MaxLossDays, OeeErrorCodes.RangeTooLarge);
        var tree = await _master.GetStationsAsync(ct);
        var ids = stationId is { } one ? new[] { one } : TrackedUnder(tree, parentId).Select(s => s.Id).ToArray();
        var data = (await CalculateRangeAsync(ids, from, to, ct)).GroupBy(w => w.StationId)
            .Select(g => new StationLosses(g.Key, OeeCalculator.Aggregate(g.Select(p => p.Calc.Result)), g.SelectMany(p => p.Calc.Losses).ToList()))
            .ToList();
        return (tree.ToDictionary(s => s.Id), data);
    }

    public async Task<Dictionary<Guid, LossReasonInfo>> ReasonInfoAsync(IEnumerable<LossSlice> losses, CancellationToken ct = default)
    {
        var map = new Dictionary<Guid, LossReasonInfo>();
        foreach (var id in losses.Where(l => l.LossReasonId is not null).Select(l => l.LossReasonId!.Value).Distinct())
            if (await _reasons.GetAsync(id, ct) is { } info) map[id] = info;
        return map;
    }

    /// <summary>Nhóm 6 big losses: theo lý do nếu tra được, không thì theo loại phần tử.</summary>
    public static LossCategory Category(LossSlice l, IReadOnlyDictionary<Guid, LossReasonInfo> reasons)
        => l.LossReasonId is { } id && reasons.TryGetValue(id, out var info) ? info.Category
            : l.Kind switch { LossKind.Planned => LossCategory.PlannedStop, LossKind.Setup => LossCategory.SetupAdjustment, _ => LossCategory.Breakdown };

    // ── Nội bộ ──────────────────────────────────────────────────────

    /// <summary>Tính tại chỗ một máy trên [from, to): cắt các khung ca giao với khoảng rồi gộp.</summary>
    private async Task<List<OeeSeriesPoint>> PointsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> metrics,
        string? shiftCode, CancellationToken ct)
    {
        var parts = new List<OeeResult>();
        foreach (var w in await WindowsAsync(stationId, from, to, ct))
            if (w.Clip(from, to) is { } clipped)
                parts.Add((await CalculateAsync(stationId, clipped, ct)).Result);
        if (parts.Count == 0) return new List<OeeSeriesPoint>();   // ngoài ca: không có POT

        var total = OeeCalculator.Aggregate(parts);
        var planned = metrics.Contains("planned_qty") ? await PlannedQtyAsync(stationId, from, to, ct) : 0m;
        return ToPoints(stationId, from, total, metrics, parts.Count, shiftCode, planned);
    }

    private static List<OeeSeriesPoint> ToPoints(Guid stationId, DateTimeOffset ts, OeeResult r, IEnumerable<string> metrics, int sampleN,
        string? shiftCode, decimal plannedQty)
    {
        var dims = shiftCode is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["shiftCode"] = shiftCode };
        var points = new List<OeeSeriesPoint>();
        foreach (var m in metrics)
        {
            decimal? value = m switch
            {
                "oee" => r.Oee,
                "availability" => r.Availability,
                "effectiveness" => r.Effectiveness,
                "quality" => r.QualityRatio,
                "downtime_min" => Math.Round(r.AdotSec / 60m, 2),
                "produced_qty" => r.ProducedQty,
                "planned_qty" => Math.Round(plannedQty, 3),
                "reject_rate" => r.ProducedQty > 0 ? Math.Round((r.ScrapQty + r.ReworkQty) / r.ProducedQty, 6) : null,
                _ => null
            };
            // Giá trị không xác định (vd. PBT = 0) không phát điểm — collector cần value là số
            if (value is { } v) points.Add(new OeeSeriesPoint(ts, m, "station", stationId, v, sampleN, dims));
        }
        return points;
    }

    /// <summary>Sản lượng kế hoạch: Quantity của WO trên máy chia đều theo [PlannedStart, Due], lấy phần giao với khoảng.</summary>
    private async Task<decimal> PlannedQtyAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var orders = await _execution.QueryAsync(new WorkOrderFilter(null, null, null, StationId: stationId), ct);
        decimal total = 0;
        foreach (var o in orders.Where(o => o.Status is not (ProductionOrderStatus.Cancelled or ProductionOrderStatus.Planned)))
        {
            if (o.PlannedStartUtc is not { } s || o.DueDateUtc is not { } d || d <= s) continue;
            var overlap = (Min(d, to) - Max(s, from)).TotalSeconds;
            if (overlap > 0) total += o.Quantity * (decimal)(overlap / (d - s).TotalSeconds);
        }
        return total;
    }

    private async Task<IReadOnlyList<ShiftWindow>> WindowsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // Ca qua đêm thuộc ngày bắt đầu → lùi 1 ngày
        var windows = await _master.GetPlannedWindowsAsync(stationId, DateOnly.FromDateTime(from.UtcDateTime).AddDays(-1),
            DateOnly.FromDateTime(to.UtcDateTime), ct);
        return windows.Where(w => w.StartUtc < to && w.EndUtc > from).ToList();
    }

    public static IReadOnlyList<StationInfo> TrackedUnder(IReadOnlyList<StationInfo> tree, Guid? parentId)
    {
        var tracked = tree.Where(s => s.IsOeeTracked);
        if (parentId is null) return tracked.ToList();
        var byId = tree.ToDictionary(s => s.Id);
        return tracked.Where(s => IsUnder(byId, s.Id, parentId.Value)).ToList();
    }

    private static bool IsUnder(Dictionary<Guid, StationInfo> byId, Guid id, Guid ancestor)
    {
        for (var cur = (Guid?)id; cur is { } c && byId.TryGetValue(c, out var node); cur = node.ParentId)
            if (c == ancestor) return true;
        return false;
    }

    public static Guid AncestorAt(Dictionary<Guid, StationInfo> byId, Guid id, EquipmentLevel level)
    {
        for (var cur = (Guid?)id; cur is { } c && byId.TryGetValue(c, out var node); cur = node.ParentId)
            if (node.Level == level) return c;
        return Guid.Empty;
    }

    private static EquipmentLevel ParseLevel(string level) => level.ToLowerInvariant() switch
    {
        "station" => EquipmentLevel.WorkCenter,
        "productionline" => EquipmentLevel.ProductionLine,
        "area" => EquipmentLevel.Area,
        "site" => EquipmentLevel.Site,
        _ => throw new ProductionRuleException(OeeErrorCodes.InvalidLevel, "level phải là Station|ProductionLine|Area|Site.", 400)
    };

    private static string LevelName(EquipmentLevel l) => l == EquipmentLevel.WorkCenter ? "Station" : l.ToString();

    public static void ValidateRange(DateTimeOffset from, DateTimeOffset to, int maxDays, string code, int status = 400)
    {
        if (from >= to) throw new ProductionRuleException(OeeErrorCodes.InvalidRange, "from phải trước to.", 400);
        if (to - from > TimeSpan.FromDays(maxDays)) throw new ProductionRuleException(code, $"Khoảng tối đa {maxDays} ngày.", status);
    }

    private static DateTimeOffset Day(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    private static DateTimeOffset Floor(DateTimeOffset t, TimeSpan span) => new(t.UtcTicks - t.UtcTicks % span.Ticks, TimeSpan.Zero);
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
