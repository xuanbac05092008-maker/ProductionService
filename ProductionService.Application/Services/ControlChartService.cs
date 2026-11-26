using MES.Contracts.Notifications;
using Microsoft.Extensions.Logging;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

/// <summary>Một điểm theo ca của biểu đồ kiểm soát (S1).</summary>
public sealed record ControlChartPointDto(DateTimeOffset PeriodStartUtc, DateOnly ShiftDate, string? ShiftCode, double Value,
    double Z, double Ucl, double Lcl, double CPlus, double CMinus, double CusumLimit, bool EwmaViolation, bool CusumViolation);

public sealed record ControlChartDto(Guid StationId, string? StationCode, string Metric, double Center, double Sigma,
    ControlChartParameters Parameters, IReadOnlyList<ControlChartPointDto> Points);

/// <summary>Một nhóm (ca) của p-chart NG (S2).</summary>
public sealed record NgChartPointDto(DateTimeOffset PeriodStartUtc, DateOnly ShiftDate, string? ShiftCode, double N, double Defects,
    double P, double Ucl, double Lcl, bool Violation);

public sealed record NgChartDto(Guid StationId, string? StationCode, double PBar, IReadOnlyList<NgChartPointDto> Points);

/// <summary>
/// R22 — EWMA/CUSUM trên chuỗi OEE/A/P/Q theo ca và p-chart tỉ lệ NG theo máy, tính từ <c>oee_results</c>
/// (không cần bảng mới). <see cref="ScanAsync"/> chạy cùng nhịp job OEE, phát <see cref="SpcTrendAlarmEvent"/>
/// khi ca mới nhất đã kết thúc vi phạm theo hướng xấu.
/// </summary>
public class ControlChartService
{
    public static readonly string[] Metrics = { "oee", "availability", "effectiveness", "quality" };
    public const int MaxDays = 366;
    public const int ScanLookbackDays = 30;
    public const string InvalidParameters = "INVALID_PARAMETERS";

    private readonly IOeeMasterDirectory _master;
    private readonly IOeeResultRepository _results;
    private readonly IAlertPublisher _publisher;
    private readonly AlertDedup _dedup;
    private readonly TimeProvider _time;
    private readonly ILogger<ControlChartService> _logger;

    public ControlChartService(IOeeMasterDirectory master, IOeeResultRepository results, IAlertPublisher publisher, AlertDedup dedup,
        TimeProvider time, ILogger<ControlChartService> logger)
    {
        _master = master;
        _results = results;
        _publisher = publisher;
        _dedup = dedup;
        _time = time;
        _logger = logger;
    }

    /// <summary>S1 — EWMA + CUSUM trên một chỉ số theo ca.</summary>
    public async Task<ControlChartDto> TrendAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, string metric,
        ControlChartParameters parameters, CancellationToken ct = default)
    {
        OeeService.ValidateRange(from, to, MaxDays, OeeErrorCodes.RangeTooLarge);
        metric = NormalizeMetric(metric);
        var rows = (await _results.QueryAsync(new[] { stationId }, from, to, ct))
            .Select(r => (Row: r, Value: MetricValue(r, metric)))
            .Where(x => x.Value is not null)
            .OrderBy(x => x.Row.PeriodStartUtc)
            .ToList();

        var chart = Run(() => ControlChartCalculator.Trend(rows.Select(x => (double)x.Value!.Value).ToList(), parameters));
        var points = rows.Select((x, i) =>
        {
            var e = chart.Ewma[i];
            var c = chart.Cusum[i];
            return new ControlChartPointDto(x.Row.PeriodStartUtc, x.Row.ShiftDate, x.Row.ShiftCode, e.Value, e.Z, e.Ucl, e.Lcl,
                c.CPlus, c.CMinus, c.Limit, e.Violation, c.Violation);
        }).ToList();

        return new ControlChartDto(stationId, await StationCodeAsync(stationId, ct), metric, chart.Center, chart.Sigma, parameters, points);
    }

    /// <summary>S2 — p-chart tỉ lệ NG theo ca: n = sản lượng, d = sản lượng − hàng tốt.</summary>
    public async Task<NgChartDto> NgAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        OeeService.ValidateRange(from, to, MaxDays, OeeErrorCodes.RangeTooLarge);
        var rows = (await _results.QueryAsync(new[] { stationId }, from, to, ct))
            .Where(r => r.ProducedQty > 0)
            .OrderBy(r => r.PeriodStartUtc)
            .ToList();

        var chart = Run(() => ControlChartCalculator.PChart(rows.Select(r => ((double)r.ProducedQty, (double)(r.ProducedQty - r.GoodQty))).ToList()));
        var points = rows.Select((r, i) =>
        {
            var p = chart.Points[i];
            return new NgChartPointDto(r.PeriodStartUtc, r.ShiftDate, r.ShiftCode, p.N, p.Defects, p.P, p.Ucl, p.Lcl, p.Violation);
        }).ToList();

        return new NgChartDto(stationId, await StationCodeAsync(stationId, ct), chart.PBar, points);
    }

    /// <summary>
    /// Quét máy được theo dõi OEE: EWMA/CUSUM OEE (hướng giảm) và p-chart NG (hướng tăng) trên ca đã kết thúc gần nhất.
    /// Trả về số cảnh báo đã phát.
    /// </summary>
    public async Task<int> ScanAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var stations = (await _master.GetStationsAsync(ct)).Where(s => s.IsOeeTracked).ToList();
        var sent = 0;

        foreach (var station in stations)
        {
            var rows = (await _results.QueryAsync(new[] { station.Id }, now.AddDays(-ScanLookbackDays), now, ct))
                .Where(r => r.PeriodEndUtc <= now)
                .OrderBy(r => r.PeriodStartUtc)
                .ToList();
            var last = rows.LastOrDefault();
            if (last is null) continue;
            var shiftKey = $"{last.ShiftDate:yyyyMMdd}:{last.ShiftConfigId:N}";

            var oee = rows.Where(r => r.Oee is not null).ToList();
            if (oee.Count >= ControlChartCalculator.MinSubgroups && oee[^1].Id == last.Id)
            {
                var chart = ControlChartCalculator.Trend(oee.Select(r => (double)r.Oee!.Value).ToList());
                var e = chart.Ewma[^1];
                var c = chart.Cusum[^1];
                if (e.Violation && e.Z < e.Lcl)
                    sent += await PublishAsync(station, "EWMA", "oee", "Down", e.Z, e.Lcl, $"ewma:{station.Id:N}:{shiftKey}", now, ct);
                else if (c.Violation && c.CMinus > c.Limit)
                    sent += await PublishAsync(station, "CUSUM", "oee", "Down", c.CMinus, c.Limit, $"cusum:{station.Id:N}:{shiftKey}", now, ct);
            }

            var produced = rows.Where(r => r.ProducedQty > 0).ToList();
            if (produced.Count >= ControlChartCalculator.MinSubgroups && produced[^1].Id == last.Id)
            {
                var chart = ControlChartCalculator.PChart(produced.Select(r => ((double)r.ProducedQty, (double)(r.ProducedQty - r.GoodQty))).ToList());
                var p = chart.Points[^1];
                if (p.Violation && p.P > p.Ucl)
                    sent += await PublishAsync(station, "P", "ng_rate", "Up", p.P, p.Ucl, $"pchart:{station.Id:N}:{shiftKey}", now, ct);
            }
        }

        if (sent > 0) _logger.LogInformation("[R22] Đã phát {Count} cảnh báo xu hướng", sent);
        return sent;
    }

    private async Task<int> PublishAsync(StationInfo station, string chart, string metric, string direction, double value, double limit,
        string key, DateTimeOffset now, CancellationToken ct)
    {
        if (!_dedup.ShouldSend(key, now, TimeSpan.FromHours(12))) return 0;
        await _publisher.PublishAsync(new SpcTrendAlarmEvent
        {
            EventId = Guid.NewGuid(),
            CharacteristicId = Guid.Empty,
            StationId = station.Id,
            StationCode = station.Code,
            ChartType = chart,
            Metric = metric,
            Direction = direction,
            DetectedAtUtc = now,
            Value = Math.Round(value, 4),
            Limit = Math.Round(limit, 4)
        }, ct);
        return 1;
    }

    public static decimal? MetricValue(OeeResult r, string metric) => metric switch
    {
        "availability" => r.Availability,
        "effectiveness" => r.Effectiveness,
        "quality" => r.QualityRatio,
        _ => r.Oee
    };

    private static string NormalizeMetric(string? metric)
    {
        var m = (metric ?? "oee").Trim().ToLowerInvariant();
        return Metrics.Contains(m) ? m : throw new ProductionRuleException(OeeErrorCodes.InvalidMetric, $"metric phải là {string.Join('|', Metrics)}.", 400);
    }

    private static T Run<T>(Func<T> calculate)
    {
        try
        {
            return calculate();
        }
        catch (InvalidOperationException ex) when (ex.Message == ControlChartCalculator.InsufficientSubgroups)
        {
            throw new ProductionRuleException(ControlChartCalculator.InsufficientSubgroups,
                $"Cần ít nhất {ControlChartCalculator.MinSubgroups} ca có dữ liệu để ước lượng σ.");
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new ProductionRuleException(InvalidParameters, ex.Message, 400);
        }
    }

    private async Task<string?> StationCodeAsync(Guid stationId, CancellationToken ct)
        => (await _master.GetStationsAsync(ct)).FirstOrDefault(s => s.Id == stationId)?.Code;
}
