using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Reporting;

/// <summary>Bảng báo cáo: cột + dòng (giá trị theo thứ tự cột).</summary>
public sealed record ReportTable(string Type, string GroupBy, DateTimeOffset From, DateTimeOffset To, IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows)
{
    /// <summary>Dạng JSON: mỗi dòng là object { cột: giá trị }.</summary>
    public object ToJson() => new
    {
        Type, GroupBy, From, To, Columns,
        Rows = Rows.Select(r => Columns.Select((c, i) => (c, v: r[i])).ToDictionary(x => x.c, x => x.v))
    };
}

public static class ReportErrorCodes
{
    public const string InvalidType = "INVALID_REPORT_TYPE";
    public const string InvalidGroupBy = "INVALID_GROUP_BY";
    public const string TooManyRows = "TOO_MANY_ROWS";
}

/// <summary>
/// R19 — PR26 báo cáo thống kê <c>oee</c>, <c>production</c> (từ <c>oee_results</c>, gộp bằng tổng phần tử — khớp PR18),
/// <c>downtime</c> (tính tại chỗ theo lát tổn thất R18). Xuất JSON hoặc .xlsx.
/// </summary>
public class ReportService
{
    public static readonly string[] Types = { "oee", "downtime", "production" };
    public const int MaxRows = 100_000;

    private readonly OeeService _oee;
    private readonly IOeeResultRepository _results;
    private readonly IOeeMasterDirectory _master;

    public ReportService(OeeService oee, IOeeResultRepository results, IOeeMasterDirectory master)
    {
        _oee = oee;
        _results = results;
        _master = master;
    }

    public async Task<ReportTable> BuildAsync(string type, DateTimeOffset from, DateTimeOffset to, string groupBy, CancellationToken ct = default)
    {
        type = type.ToLowerInvariant();
        if (!Types.Contains(type)) throw new ProductionRuleException(ReportErrorCodes.InvalidType, "type phải là oee|downtime|production.", 400);
        var mode = groupBy.ToLowerInvariant();
        if (mode is not ("station" or "line" or "shift" or "day"))
            throw new ProductionRuleException(ReportErrorCodes.InvalidGroupBy, "groupBy phải là Station|Line|Shift|Day.", 400);
        OeeService.ValidateRange(from, to, type == "downtime" ? OeeService.MaxLossDays : OeeService.MaxSummaryDays, OeeErrorCodes.RangeTooLarge);

        var tree = await _master.GetStationsAsync(ct);
        var byId = tree.ToDictionary(s => s.Id);
        var tracked = OeeService.TrackedUnder(tree, null).Select(s => s.Id).ToList();

        (string Key, string Label) Group(Guid station, DateOnly date, string? shiftCode) => mode switch
        {
            "station" => (station.ToString("D"), byId.TryGetValue(station, out var s) ? s.Code ?? s.Name : station.ToString("D")),
            "line" => OeeService.AncestorAt(byId, station, EquipmentLevel.ProductionLine) is var l && l != Guid.Empty && byId.TryGetValue(l, out var ln)
                ? (l.ToString("D"), ln.Code ?? ln.Name) : ("-", "(không thuộc line)"),
            "shift" => ($"{date:yyyy-MM-dd} {shiftCode}", $"{date:yyyy-MM-dd} {shiftCode}"),
            _ => (date.ToString("yyyy-MM-dd"), date.ToString("yyyy-MM-dd"))
        };

        List<string> columns;
        var rows = new List<IReadOnlyList<object?>>();
        if (type == "downtime")
        {
            var calcs = await _oee.CalculateRangeAsync(tracked, from, to, ct);
            var reasons = await _oee.ReasonInfoAsync(calcs.SelectMany(c => c.Calc.Losses), ct);
            columns = new() { "group", "reason", "lossCategory", "kind", "durationMin", "occurrences" };
            var slices = calcs.SelectMany(c => c.Calc.Losses.Select(l => (G: Group(c.StationId, c.Window.ShiftDate, c.Window.ShiftCode), L: l)));
            foreach (var g in slices.GroupBy(x => (x.G.Key, Reason: x.L.EventId is null ? "PLANNED_BREAK" : x.L.LossReasonId?.ToString("D") ?? x.L.Kind.ToString()))
                         .OrderBy(g => g.First().G.Label).ThenByDescending(g => g.Sum(x => x.L.DurationSec)))
            {
                var first = g.First().L;
                var info = first.LossReasonId is { } rid && reasons.TryGetValue(rid, out var i) ? i : null;
                var reasonLabel = first.EventId is null ? "Nghỉ theo kế hoạch" : info?.Name ?? info?.Code ?? first.State?.ToString() ?? "-";
                rows.Add(new object?[] { g.First().G.Label, reasonLabel, OeeService.Category(first, reasons).ToString(), first.Kind.ToString(),
                    Math.Round(g.Sum(x => x.L.DurationSec) / 60m, 2), g.Count() });
                Guard(rows.Count);
            }
        }
        else
        {
            var results = await _results.QueryAsync(tracked, from, to, ct);
            columns = type == "oee"
                ? new() { "group", "availability", "effectiveness", "qualityRatio", "oee", "pbtSec", "aptSec", "adotSec", "austSec", "producedQty", "goodQty", "effectivenessOver100" }
                : new() { "group", "producedQty", "goodQty", "scrapQty", "reworkQty", "qualityRatio", "missingPriQty" };
            foreach (var g in results.GroupBy(r => Group(r.StationId, r.ShiftDate, r.ShiftCode)).OrderBy(g => g.Key.Label))
            {
                var t = OeeCalculator.Aggregate(g);
                rows.Add(type == "oee"
                    ? new object?[] { g.Key.Label, t.Availability, t.Effectiveness, t.QualityRatio, t.Oee, t.PbtSec, t.AptSec, t.AdotSec, t.AustSec,
                        t.ProducedQty, t.GoodQty, t.EffectivenessOver100 }
                    : new object?[] { g.Key.Label, t.ProducedQty, t.GoodQty, t.ScrapQty, t.ReworkQty, t.QualityRatio, t.MissingPriQty });
                Guard(rows.Count);
            }
        }
        return new ReportTable(type, groupBy, from, to, columns, rows);
    }

    private static void Guard(int count)
    {
        if (count > MaxRows) throw new ProductionRuleException(ReportErrorCodes.TooManyRows, $"Báo cáo vượt {MaxRows} dòng — thu hẹp khoảng.", 413);
    }
}
