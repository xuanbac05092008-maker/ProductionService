using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

/// <summary>Khung ca đã áp lịch ngày (CF9) và giờ nghỉ.</summary>
public sealed record ShiftWindow(Guid ShiftConfigId, string? ShiftCode, DateOnly ShiftDate, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    IReadOnlyList<BreakWindow> Breaks)
{
    /// <summary>Cắt khung ca theo [from, to) (PR25 cửa sổ collector, bucket giờ).</summary>
    public ShiftWindow? Clip(DateTimeOffset from, DateTimeOffset to)
    {
        var s = StartUtc > from ? StartUtc : from;
        var e = EndUtc < to ? EndUtc : to;
        return e > s ? this with { StartUtc = s, EndUtc = e } : null;
    }
}

public sealed record BreakWindow(DateTimeOffset StartUtc, DateTimeOffset EndUtc, bool IsPlannedDowntime);

/// <summary>Sản lượng có gắn WO (để tra PRI theo mã hàng).</summary>
public sealed record QtySlice(decimal Qty, Guid? ProductionOrderId);

public static class OeeWarnings
{
    public const string NegativeGoodQty = "NEGATIVE_GOOD_QTY";
    public const string MissingPri = "MISSING_PRI";
}

/// <summary>Đầu vào tính OEE một máy × một khung.</summary>
public sealed class OeeInput
{
    public required Guid StationId { get; init; }
    public required ShiftWindow Window { get; init; }
    public IReadOnlyList<EquipmentStateEvent> Events { get; init; } = Array.Empty<EquipmentStateEvent>();
    /// <summary><c>production_counts</c> nguồn Auto trong khung (bucket 1 phút).</summary>
    public IReadOnlyList<ProductionCount> AutoCounts { get; init; } = Array.Empty<ProductionCount>();
    /// <summary>Báo cáo chưa hủy của máy trong khung.</summary>
    public IReadOnlyList<ProductionReport> Reports { get; init; } = Array.Empty<ProductionReport>();
    /// <summary>Lý do dừng có tính kế hoạch (PlannedStop / IsPlanned) → PDOT.</summary>
    public Func<Guid?, bool> IsPlannedReason { get; init; } = _ => false;
    /// <summary>PRI (giây/đơn vị) theo WO đang chạy; null = không tra được.</summary>
    public Func<Guid?, decimal?> PriSecForOrder { get; init; } = _ => null;
    /// <summary>Thời điểm tính: ca đang chạy chỉ tính tới đây.</summary>
    public required DateTimeOffset NowUtc { get; init; }
    public int FinalizeAfterHours { get; init; } = OeeSettings.DefaultFinalizeAfterHours;
}

/// <summary>Loại phần tử thời gian ISO của một lát tổn thất.</summary>
public enum LossKind
{
    /// <summary>PDOT — giờ nghỉ kế hoạch hoặc dừng có lý do kế hoạch.</summary>
    Planned,
    /// <summary>ADOT — Down/Offline/Idle không kế hoạch.</summary>
    Downtime,
    /// <summary>AUST — Setup.</summary>
    Setup
}

/// <summary>
/// R18 — một lát tổn thất (đã cắt theo khung và trừ giờ nghỉ, cùng cách với phần tử OEE):
/// Σ lát = PDOT + ADOT + AUST của khung. <see cref="EventId"/> null = giờ nghỉ kế hoạch.
/// </summary>
public sealed record LossSlice(LossKind Kind, Guid? EventId, EquipmentState? State, Guid? LossReasonId, int DurationSec);

public sealed record OeeCalculation(OeeResult Result, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<LossSlice> Losses { get; init; } = Array.Empty<LossSlice>();
}

/// <summary>
/// Engine OEE theo ISO 22400-2 (module-productionservice.md §5 quy tắc 6–12, bài học L1–L3). Hàm thuần.
/// <list type="bullet">
/// <item>Giờ nghỉ kế hoạch là PDOT, không phải ADOT → không làm giảm A (L1).</item>
/// <item>E không chặn trần, E &gt; 1 bật cờ (L2).</item>
/// <item>QR = GQ/PQ, không cộng rework (L3).</item>
/// <item>Gộp: cộng phần tử thời gian/số lượng rồi mới chia (<see cref="Aggregate"/>).</item>
/// </list>
/// </summary>
public static class OeeCalculator
{
    public static OeeCalculation Calculate(OeeInput input)
    {
        var w = input.Window;
        var warnings = new List<string>();
        var start = w.StartUtc;
        var end = w.EndUtc < input.NowUtc ? w.EndUtc : input.NowUtc;
        if (end < start) end = start;

        var pot = Sec(end - start);
        var breaks = Merge(w.Breaks.Where(b => b.IsPlannedDowntime).Select(b => (Max(b.StartUtc, start), Min(b.EndUtc, end))));
        var breakSec = breaks.Sum(b => Sec(b.Item2 - b.Item1));

        double plannedStop = 0, adot = 0, aust = 0, covered = 0;
        var losses = breaks.Select(b => new LossSlice(LossKind.Planned, null, null, null, Sec(b.Item2 - b.Item1))).Where(l => l.DurationSec > 0).ToList();
        foreach (var e in input.Events)
        {
            var s = Max(e.StartedAtUtc, start);
            var f = Min(e.EndedAtUtc ?? end, end);
            if (f <= s) continue;
            // Phần trùng giờ nghỉ đã là PDOT — không tính lại (L1)
            var sec = (f - s).TotalSeconds - Overlap(breaks, s, f);
            if (sec <= 0) continue;

            if (e.State != EquipmentState.Offline) covered += sec;
            LossKind? kind = null;
            if (e.State == EquipmentState.PlannedStop || input.IsPlannedReason(e.LossReasonId)) { plannedStop += sec; kind = LossKind.Planned; }
            else if (e.State is EquipmentState.Down or EquipmentState.Offline or EquipmentState.Idle) { adot += sec; kind = LossKind.Downtime; }
            else if (e.State == EquipmentState.Setup) { aust += sec; kind = LossKind.Setup; }
            if (kind is { } k) losses.Add(new LossSlice(k, e.Id, e.State, e.LossReasonId, (int)Math.Round(sec)));
        }

        var pdot = breakSec + (int)Math.Round(plannedStop);
        var pbt = Math.Max(0, pot - pdot);
        var adotSec = (int)Math.Round(adot);
        var austSec = (int)Math.Round(aust);
        var apt = Math.Max(0, pbt - adotSec - austSec);

        // Số lượng (quy tắc 7): PQ ưu tiên bộ đếm Auto; SQ/RQ luôn từ báo cáo
        var hasCounter = input.AutoCounts.Count > 0;
        var produced = hasCounter
            ? input.AutoCounts.Select(c => new QtySlice(c.TotalQty, c.ProductionOrderId)).ToList()
            : input.Reports.Select(r => new QtySlice(r.GoodQty + r.ScrapQty + r.ReworkQty, r.ProductionOrderId)).ToList();
        var pq = produced.Sum(p => p.Qty);
        var sq = input.Reports.Sum(r => r.ScrapQty);
        var rq = input.Reports.Sum(r => r.ReworkQty);
        var gq = pq - sq - rq;
        if (gq < 0)
        {
            warnings.Add(OeeWarnings.NegativeGoodQty);
            gq = 0;
        }

        // Quy tắc 8: sản lượng không có PRI bị loại khỏi tử số E
        decimal priQtySec = 0, missing = 0;
        foreach (var p in produced.Where(p => p.Qty > 0))
        {
            if (input.PriSecForOrder(p.ProductionOrderId) is { } pri and > 0) priQtySec += pri * p.Qty;
            else missing += p.Qty;
        }
        if (missing > 0) warnings.Add(OeeWarnings.MissingPri);

        var result = new OeeResult
        {
            StationId = input.StationId,
            ShiftConfigId = w.ShiftConfigId,
            ShiftCode = w.ShiftCode,
            ShiftDate = w.ShiftDate,
            PeriodStartUtc = w.StartUtc,
            PeriodEndUtc = w.EndUtc,
            PotSec = pot,
            PdotSec = pdot,
            PbtSec = pbt,
            AdotSec = adotSec,
            AustSec = austSec,
            AptSec = apt,
            PriQtySec = Math.Round(priQtySec, 4),
            ProducedQty = pq,
            GoodQty = gq,
            ScrapQty = sq,
            ReworkQty = rq,
            MissingPriQty = missing,
            DataCoverage = pot - breakSec > 0 ? Round((decimal)(covered / (pot - breakSec)), 4) : 0m,
            IsFinal = input.NowUtc >= w.EndUtc.AddHours(input.FinalizeAfterHours),
            CalculatedAtUtc = input.NowUtc
        };
        ApplyRatios(result);
        return new OeeCalculation(result, warnings) { Losses = losses };
    }

    /// <summary>
    /// A/E/QR/OEE từ phần tử (dùng cho cả một ca lẫn tổng gộp). PBT = 0 (ngày nghỉ) → tất cả null (quy tắc 12).
    /// OEE = 0 khi một thừa số bằng 0 (vd. có APT nhưng PQ = 0 → E = 0), null khi thiếu thừa số.
    /// </summary>
    public static void ApplyRatios(OeeResult r)
    {
        // Ngày nghỉ (PBT = 0) hoặc không có dữ liệu nào (độ phủ 0, không sản lượng): không suy ra A = 100 %/OEE = 0 %.
        if (r.PbtSec <= 0 || IsNoData(r))
        {
            r.Availability = r.Effectiveness = r.QualityRatio = r.Oee = null;
            r.EffectivenessOver100 = false;
            return;
        }
        r.Availability = Round((decimal)r.AptSec / r.PbtSec, 6);
        // Sản lượng có nhưng không tra được PRI nào (máy chạy không có lệnh/không khai báo chu kỳ lý tưởng):
        // E chưa xác định — không được báo 0% (cờ MissingPriQty/MISSING_PRI chỉ ra nguyên nhân).
        var priUnknown = r.PriQtySec == 0m && r.MissingPriQty > 0m;
        r.Effectiveness = r.AptSec > 0 && !priUnknown ? Round(r.PriQtySec / r.AptSec, 6) : null;
        r.QualityRatio = r.ProducedQty > 0 ? Round(r.GoodQty / r.ProducedQty, 6) : null;
        r.EffectivenessOver100 = r.Effectiveness > 1m;

        if (r.Availability == 0m || r.Effectiveness == 0m || r.QualityRatio == 0m) r.Oee = 0m;
        else if (r.Availability is { } a && r.Effectiveness is { } e && r.QualityRatio is { } q) r.Oee = Round(a * e * q, 6);
        else r.Oee = null;
    }

    /// <summary>Quy tắc 10: gộp nhiều máy/ca/ngày bằng tổng phần tử rồi mới chia — không trung bình tỉ lệ.</summary>
    public static OeeResult Aggregate(IEnumerable<OeeResult> results)
    {
        // Ca không có dữ liệu (độ phủ 0, không sản lượng) không được cộng: APT = PBT của nó sẽ thổi phồng A tổng.
        var list = results.Where(r => !IsNoData(r)).ToList();
        var total = new OeeResult
        {
            PotSec = list.Sum(r => r.PotSec),
            PdotSec = list.Sum(r => r.PdotSec),
            PbtSec = list.Sum(r => r.PbtSec),
            AdotSec = list.Sum(r => r.AdotSec),
            AustSec = list.Sum(r => r.AustSec),
            AptSec = list.Sum(r => r.AptSec),
            PriQtySec = list.Sum(r => r.PriQtySec),
            ProducedQty = list.Sum(r => r.ProducedQty),
            GoodQty = list.Sum(r => r.GoodQty),
            ScrapQty = list.Sum(r => r.ScrapQty),
            ReworkQty = list.Sum(r => r.ReworkQty),
            MissingPriQty = list.Sum(r => r.MissingPriQty),
            IsFinal = list.Count > 0 && list.All(r => r.IsFinal)
        };
        if (list.Count > 0)
        {
            total.PeriodStartUtc = list.Min(r => r.PeriodStartUtc);
            total.PeriodEndUtc = list.Max(r => r.PeriodEndUtc);
        }
        var weight = list.Sum(r => (decimal)r.PotSec);
        total.DataCoverage = weight > 0 ? Round(list.Sum(r => r.DataCoverage * r.PotSec) / weight, 4) : 0m;
        ApplyRatios(total);
        return total;
    }

    /// <summary>Khung có kế hoạch nhưng không có dữ liệu trạng thái nào và không có sản lượng (máy chưa kết nối).</summary>
    public static bool IsNoData(OeeResult r) => r.PbtSec > 0 && r.DataCoverage == 0m && r.ProducedQty == 0m;

    private static int Sec(TimeSpan t) => (int)Math.Round(Math.Max(0, t.TotalSeconds));
    private static decimal Round(decimal v, int digits) => Math.Round(v, digits, MidpointRounding.AwayFromZero);
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private static List<(DateTimeOffset, DateTimeOffset)> Merge(IEnumerable<(DateTimeOffset S, DateTimeOffset E)> spans)
    {
        var merged = new List<(DateTimeOffset, DateTimeOffset)>();
        foreach (var (s, e) in spans.Where(x => x.E > x.S).OrderBy(x => x.S))
        {
            if (merged.Count > 0 && s <= merged[^1].Item2)
                merged[^1] = (merged[^1].Item1, Max(merged[^1].Item2, e));
            else merged.Add((s, e));
        }
        return merged;
    }

    private static double Overlap(List<(DateTimeOffset S, DateTimeOffset E)> spans, DateTimeOffset s, DateTimeOffset e)
        => spans.Sum(b => Math.Max(0, (Min(b.E, e) - Max(b.S, s)).TotalSeconds));
}
