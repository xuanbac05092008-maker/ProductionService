using FluentAssertions;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R16;

/// <summary>
/// R16 — engine OEE ISO 22400-2 với đáp án tính tay (module-productionservice.md §7: 8 ca kiểm + L1, L3, gộp).
/// Quy ước chung: ca 06:00–14:00 (POT 28 800 s), PRI 30 s/đơn vị cho WO <see cref="Order"/>.
/// </summary>
public class R16OeeCalculatorTests
{
    private static readonly Guid Station = Guid.NewGuid(), Order = Guid.NewGuid(), Shift = Guid.NewGuid(), PlannedReason = Guid.NewGuid();
    private static readonly DateOnly Date = new(2026, 10, 5);
    private static DateTimeOffset T(int h, int m = 0, int dayOffset = 0) => new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero).AddDays(dayOffset).AddHours(h).AddMinutes(m);

    private static ShiftWindow Window(DateTimeOffset start, DateTimeOffset end, params BreakWindow[] breaks)
        => new(Shift, "A", Date, start, end, breaks);

    private static EquipmentStateEvent Ev(EquipmentState s, DateTimeOffset from, DateTimeOffset? to, Guid? reason = null)
        => new() { Id = Guid.NewGuid(), StationId = Station, State = s, StartedAtUtc = from, EndedAtUtc = to, LossReasonId = reason };

    private static ProductionCount Count(decimal qty, Guid? order = null)
        => new() { StationId = Station, BucketStartUtc = T(7), TotalQty = qty, Source = ProductionCountSource.Auto, ProductionOrderId = order ?? Order };

    private static ProductionReport Rep(decimal good, decimal scrap = 0, decimal rework = 0)
        => new() { StationId = Station, ProductionOrderId = Order, GoodQty = good, ScrapQty = scrap, ReworkQty = rework };

    private static OeeCalculation Calc(ShiftWindow w, IEnumerable<EquipmentStateEvent> events, IEnumerable<ProductionCount>? counts = null,
        IEnumerable<ProductionReport>? reports = null, DateTimeOffset? now = null)
        => OeeCalculator.Calculate(new OeeInput
        {
            StationId = Station,
            Window = w,
            Events = events.ToList(),
            AutoCounts = (counts ?? Array.Empty<ProductionCount>()).ToList(),
            Reports = (reports ?? Array.Empty<ProductionReport>()).ToList(),
            IsPlannedReason = r => r == PlannedReason,
            PriSecForOrder = o => o == Order ? 30m : null,
            NowUtc = now ?? T(20, 0, 1)
        });

    private static void Ratios(OeeResult r, decimal? a, decimal? e, decimal? q, decimal? oee)
    {
        Check(r.Availability, a, "A");
        Check(r.Effectiveness, e, "E");
        Check(r.QualityRatio, q, "QR");
        Check(r.Oee, oee, "OEE");

        static void Check(decimal? actual, decimal? expected, string name)
        {
            if (expected is null) actual.Should().BeNull(name);
            else actual!.Value.Should().BeApproximately(expected.Value, 0.00001m, name);
        }
    }

    private static readonly BreakWindow Lunch = new(T(10), T(10, 30), IsPlannedDowntime: true);

    /// <summary>Ca 1 — ca thường: dừng 30', nghỉ trưa 30', 800 sp, phế 16, làm lại 8.</summary>
    [Fact]
    public void Case1_NormalShift()
    {
        var r = Calc(Window(T(6), T(14), Lunch),
            new[] { Ev(EquipmentState.Running, T(6), T(8)), Ev(EquipmentState.Down, T(8), T(8, 30)), Ev(EquipmentState.Running, T(8, 30), T(14)) },
            new[] { Count(800) }, new[] { Rep(776, 16, 8) }).Result;

        (r.PotSec, r.PdotSec, r.PbtSec, r.AdotSec, r.AustSec, r.AptSec).Should().Be((28800, 1800, 27000, 1800, 0, 25200));
        (r.ProducedQty, r.GoodQty, r.PriQtySec).Should().Be((800m, 776m, 24000m));
        // A = 25200/27000; E = 24000/25200; QR = 776/800
        Ratios(r, 0.933333m, 0.952381m, 0.97m, 0.862222m);
        r.DataCoverage.Should().Be(1m);
    }

    /// <summary>Ca 2 — ca qua đêm 22:00–06:00: chạy suốt, 900 sp.</summary>
    [Fact]
    public void Case2_OvernightShift()
    {
        var r = Calc(Window(T(22), T(6, 0, 1)), new[] { Ev(EquipmentState.Running, T(20), null) }, new[] { Count(900) }, now: T(12, 0, 1)).Result;
        (r.PotSec, r.AptSec).Should().Be((28800, 28800));
        // E = 900 × 30 / 28800; không phế → QR = 1
        Ratios(r, 1m, 0.9375m, 1m, 0.9375m);
    }

    /// <summary>Ca 3 — có giờ nghỉ, máy Idle trong giờ nghỉ (bài học L1): A không giảm. Không có bộ đếm → PQ từ báo cáo.</summary>
    [Fact]
    public void Case3_BreakDoesNotReduceAvailability_L1()
    {
        var r = Calc(Window(T(6), T(14), Lunch),
            new[] { Ev(EquipmentState.Running, T(6), T(10)), Ev(EquipmentState.Idle, T(10), T(10, 30)), Ev(EquipmentState.Running, T(10, 30), T(14)) },
            reports: new[] { Rep(500) }).Result;

        (r.PdotSec, r.PbtSec, r.AdotSec, r.AptSec).Should().Be((1800, 27000, 0, 27000));
        r.Availability.Should().Be(1m, "Idle trong giờ nghỉ kế hoạch là PDOT, không phải ADOT");
        Ratios(r, 1m, 0.555556m, 1m, 0.555556m);
    }

    /// <summary>Ca 4 — dừng 13:00–15:00 vắt qua biên ca 14:00: ca này chỉ nhận 1 giờ.</summary>
    [Fact]
    public void Case4_DowntimeAcrossShiftBoundary_IsCut()
    {
        var events = new[] { Ev(EquipmentState.Running, T(6), T(13)), Ev(EquipmentState.Down, T(13), T(15)), Ev(EquipmentState.Running, T(15), T(22)) };
        var morning = Calc(Window(T(6), T(14)), events, new[] { Count(700) }).Result;
        morning.AdotSec.Should().Be(3600);
        Ratios(morning, 0.875m, 0.833333m, 1m, 0.729167m);

        var afternoon = Calc(Window(T(14), T(22)) with { ShiftCode = "B" }, events).Result;
        afternoon.AdotSec.Should().Be(3600, "phần còn lại thuộc ca sau");
    }

    /// <summary>Ca 5 — E &gt; 1 (PRI khai sai, bài học L2): không chặn trần, bật cờ.</summary>
    [Fact]
    public void Case5_EffectivenessOver100_NotCapped()
    {
        var r = Calc(Window(T(6), T(14)), new[] { Ev(EquipmentState.Running, T(6), T(14)) }, new[] { Count(1000) }).Result;
        r.Effectiveness.Should().BeApproximately(1.041667m, 0.00001m);
        r.EffectivenessOver100.Should().BeTrue();
        r.Oee.Should().BeApproximately(1.041667m, 0.00001m);
    }

    /// <summary>Ca 6 — PQ = 0: chạy mà không ra sản phẩm → E = 0, QR không xác định, OEE = 0.</summary>
    [Fact]
    public void Case6_ZeroProduction()
    {
        var r = Calc(Window(T(6), T(14)), new[] { Ev(EquipmentState.Running, T(6), T(14)) }).Result;
        Ratios(r, 1m, 0m, null, 0m);
    }

    /// <summary>Ca 7 — ngày nghỉ (PBT = 0): A/E/QR/OEE null, không kéo trung bình khi gộp.</summary>
    [Fact]
    public void Case7_Holiday_NullAndExcludedFromAggregate()
    {
        var holiday = Calc(Window(T(6), T(14), new BreakWindow(T(6), T(14), true)), Array.Empty<EquipmentStateEvent>()).Result;
        holiday.PbtSec.Should().Be(0);
        Ratios(holiday, null, null, null, null);

        var normal = Calc(Window(T(6), T(14)), new[] { Ev(EquipmentState.Running, T(6), T(14)) }, new[] { Count(800) }).Result;
        OeeCalculator.Aggregate(new[] { holiday, normal }).Oee.Should().Be(normal.Oee);
    }

    /// <summary>Ca 8 — mất kết nối nửa ca: Offline tính vào ADOT, độ phủ dữ liệu 50 %.</summary>
    [Fact]
    public void Case8_Offline()
    {
        var r = Calc(Window(T(6), T(14)),
            new[] { Ev(EquipmentState.Running, T(6), T(10)), Ev(EquipmentState.Offline, T(10), T(14), SystemLossReasons.Offline) },
            new[] { Count(400) }).Result;
        r.AdotSec.Should().Be(14400);
        r.DataCoverage.Should().Be(0.5m);
        Ratios(r, 0.5m, 0.833333m, 1m, 0.416667m);
    }

    /// <summary>L3 — QR = GQ/PQ, không cộng rework: PQ 100, phế 5, làm lại 10 → 0,85 (không phải 0,95).</summary>
    [Fact]
    public void QualityRatio_ExcludesRework_L3()
    {
        var r = Calc(Window(T(6), T(14)), new[] { Ev(EquipmentState.Running, T(6), T(14)) }, new[] { Count(100) }, new[] { Rep(85, 5, 10) }).Result;
        r.GoodQty.Should().Be(85);
        r.QualityRatio.Should().Be(0.85m);
    }

    /// <summary>Gộp 2 máy PBT khác nhau: A = ΣAPT/ΣPBT, không trung bình tỉ lệ.</summary>
    [Fact]
    public void Aggregate_SumsElements_NotAverageOfRatios()
    {
        var m1 = new OeeResult { PbtSec = 27000, AptSec = 25200, PriQtySec = 24000, ProducedQty = 800, GoodQty = 776 };
        var m2 = new OeeResult { PbtSec = 10000, AptSec = 5000, PriQtySec = 4000, ProducedQty = 100, GoodQty = 100 };
        OeeCalculator.ApplyRatios(m1);
        OeeCalculator.ApplyRatios(m2);

        var total = OeeCalculator.Aggregate(new[] { m1, m2 });
        total.Availability.Should().BeApproximately(30200m / 37000m, 0.000001m);
        total.Availability.Should().NotBe((m1.Availability + m2.Availability) / 2);
        total.Effectiveness.Should().BeApproximately(28000m / 30200m, 0.000001m);
        total.QualityRatio.Should().BeApproximately(876m / 900m, 0.000001m);
    }

    [Fact]
    public void PlannedReason_Setup_AndNegativeGood_AndMissingPri()
    {
        var r = Calc(Window(T(6), T(14)),
            new[]
            {
                Ev(EquipmentState.Running, T(6), T(8)), Ev(EquipmentState.Idle, T(8), T(9), PlannedReason),
                Ev(EquipmentState.Setup, T(9), T(10)), Ev(EquipmentState.Running, T(10), T(14))
            },
            new[] { Count(10), Count(5, order: Guid.NewGuid()) }, new[] { Rep(0, 20) });

        (r.Result.PdotSec, r.Result.AustSec, r.Result.AdotSec).Should().Be((3600, 3600, 0), "Idle có lý do kế hoạch → PDOT; Setup → AUST");
        r.Result.GoodQty.Should().Be(0);
        r.Warnings.Should().Contain(OeeWarnings.NegativeGoodQty).And.Contain(OeeWarnings.MissingPri);
        r.Result.MissingPriQty.Should().Be(5);
        r.Result.PriQtySec.Should().Be(300, "chỉ 10 sp có PRI");
    }

    [Fact]
    public void RunningShift_UsesElapsedTime_AndFinalizesAfterHours()
    {
        var running = Calc(Window(T(6), T(14)), new[] { Ev(EquipmentState.Running, T(6), null) }, now: T(10)).Result;
        running.PotSec.Should().Be(4 * 3600);
        running.IsFinal.Should().BeFalse();

        Calc(Window(T(6), T(14)), Array.Empty<EquipmentStateEvent>(), now: T(14, 0, 1)).Result.IsFinal.Should().BeTrue("24 giờ sau khi kết thúc ca");
        Calc(Window(T(6), T(14)), Array.Empty<EquipmentStateEvent>(), now: T(13, 59, 1)).Result.IsFinal.Should().BeFalse();
    }

    [Fact]
    public void ShiftWindow_Clip()
    {
        var w = Window(T(6), T(14));
        w.Clip(T(13), T(15))!.StartUtc.Should().Be(T(13));
        w.Clip(T(13), T(15))!.EndUtc.Should().Be(T(14));
        w.Clip(T(14), T(15)).Should().BeNull();
    }
    /// <summary>Máy chạy không có lệnh (không tra được PRI): E và OEE chưa xác định, không phải 0%.</summary>
    [Fact]
    public void NoKnownPri_EffectivenessAndOeeAreUndefined_NotZero()
    {
        var calc = OeeCalculator.Calculate(new OeeInput
        {
            StationId = Station,
            Window = Window(T(6), T(14)),
            Events = new[] { Ev(EquipmentState.Running, T(6), T(14)) },
            AutoCounts = new[] { new ProductionCount { StationId = Station, BucketStartUtc = T(7), TotalQty = 500, Source = ProductionCountSource.Auto } },
            PriSecForOrder = _ => null,
            NowUtc = T(20, 0, 1)
        });

        calc.Result.Availability.Should().Be(1m);
        calc.Result.MissingPriQty.Should().Be(500);
        calc.Result.Effectiveness.Should().BeNull();
        calc.Result.Oee.Should().BeNull();
        calc.Warnings.Should().Contain(OeeWarnings.MissingPri);

        var noOutput = Calc(Window(T(6), T(14)), new[] { Ev(EquipmentState.Running, T(6), T(14)) }).Result;
        noOutput.Effectiveness.Should().Be(0m, "chạy cả ca mà không có sản lượng vẫn là E = 0");
    }

    /// <summary>Máy chưa kết nối (không sự kiện, không sản lượng): mọi tỉ lệ để trống và không làm sai tổng hợp.</summary>
    [Fact]
    public void NoData_RatiosUndefined_AndExcludedFromAggregate()
    {
        var empty = Calc(Window(T(6), T(14)), Array.Empty<EquipmentStateEvent>()).Result;
        empty.DataCoverage.Should().Be(0m);
        Ratios(empty, null, null, null, null);
        OeeCalculator.IsNoData(empty).Should().BeTrue();

        var real = Calc(Window(T(6), T(14)),
            new[] { Ev(EquipmentState.Running, T(6), T(10)), Ev(EquipmentState.Down, T(10), T(14)) },
            new[] { Count(400) }).Result;
        var total = OeeCalculator.Aggregate(new[] { real, empty });
        total.Availability.Should().Be(real.Availability, "ca không dữ liệu không được kéo A lên 100 %");
        total.Oee.Should().Be(real.Oee);
    }
}
