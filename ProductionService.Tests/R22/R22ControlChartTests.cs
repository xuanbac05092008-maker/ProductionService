using FluentAssertions;
using MES.Contracts.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R22;

/// <summary>R22 — EWMA/CUSUM/p-chart trong ProductionService (thay AnalyticsService đã gỡ).</summary>
public class R22ControlChartTests
{
    // Montgomery, Introduction to SPC, Table 9.1: 20 mẫu N(10,1) rồi 10 mẫu N(11,1).
    private static readonly double[] Montgomery =
    {
        9.45, 7.99, 9.29, 11.66, 12.16, 10.18, 8.04, 11.46, 9.20, 10.34, 9.03, 11.47, 10.51, 9.40, 10.08,
        9.37, 10.62, 10.31, 8.52, 10.84, 10.90, 9.33, 12.29, 11.50, 10.60, 11.08, 10.38, 11.62, 11.31, 10.52
    };

    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid();

    [Fact]
    public void Cusum_MatchesTextbook_SignalAtSample29()
    {
        var points = ControlChartCalculator.Cusum(Montgomery, 10, 1, new ControlChartParameters(K: 0.5, H: 5));

        points.First(p => p.Violation).Index.Should().Be(28);
        points[28].CPlus.Should().BeApproximately(5.28, 0.005);
        points.Take(28).Should().OnlyContain(p => !p.Violation);
    }

    [Fact]
    public void Ewma_LimitsWidenToSteadyState_AndDetectShift()
    {
        var p = new ControlChartParameters(Lambda: 0.2, L: 3);
        var points = ControlChartCalculator.Ewma(Montgomery, 10, 1, p);

        (points[0].Ucl - 10).Should().BeApproximately(0.6, 1e-9, "L·σ·√(λ/(2−λ)·(1−(1−λ)²)) = 3·0,2");
        (points[^1].Ucl - 10).Should().BeApproximately(1.0, 1e-3, "tiệm cận L·σ·√(λ/(2−λ)) = 1");
        points[0].Z.Should().BeApproximately(0.2 * 9.45 + 0.8 * 10, 1e-9);

        var slow = ControlChartCalculator.Ewma(Montgomery, 10, 1, new ControlChartParameters(Lambda: 0.1, L: 2.7));
        slow.First(x => x.Violation).Index.Should().Be(28);
    }

    [Fact]
    public void Trend_EstimatesSigmaFromMovingRange_AndRequiresEightSubgroups()
    {
        ControlChartCalculator.EstimateSigma(new[] { 1d, 3, 1, 3 }).Should().BeApproximately(2 / 1.128, 1e-9);
        ControlChartCalculator.EstimateSigma(new[] { 0.8, 0.8, 0.8 }).Should().Be(0);

        var act = () => ControlChartCalculator.Trend(new[] { 1d, 2, 3 });
        act.Should().Throw<InvalidOperationException>().WithMessage(ControlChartCalculator.InsufficientSubgroups);

        var flat = ControlChartCalculator.Trend(Enumerable.Repeat(0.8, 10).ToList());
        flat.Ewma.Should().OnlyContain(x => !x.Violation, "σ = 0 không được sinh cảnh báo giả");
    }

    [Fact]
    public void PChart_LimitsVaryWithN_AndLclClampedAtZero()
    {
        var groups = new List<(double, double)> { (100, 2), (400, 8), (100, 3), (200, 4), (100, 1), (100, 2), (100, 2), (100, 20) };
        var result = ControlChartCalculator.PChart(groups);

        result.PBar.Should().BeApproximately(42d / 1200, 1e-12);
        result.Points[1].Ucl.Should().BeLessThan(result.Points[0].Ucl, "n lớn → giới hạn hẹp hơn");
        result.Points.Should().OnlyContain(p => p.Lcl >= 0);
        result.Points[^1].Violation.Should().BeTrue("20% NG vượt UCL");
        result.Points.Take(7).Should().OnlyContain(p => !p.Violation);
    }

    [Fact]
    public async Task Service_RejectsUnknownMetric_AndReportsInsufficientSubgroups()
    {
        var (svc, _, results) = Create();
        results.AddRange(Shifts(3, _ => 0.8m, _ => 100));

        var bad = () => svc.TrendAsync(Station, Now.AddDays(-10), Now, "speed", ControlChartParameters.Default);
        (await bad.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be(OeeErrorCodes.InvalidMetric);

        var few = () => svc.TrendAsync(Station, Now.AddDays(-10), Now, "oee", ControlChartParameters.Default);
        (await few.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be(ControlChartCalculator.InsufficientSubgroups);

        var param = () => svc.TrendAsync(Station, Now.AddDays(-10), Now, "oee", new ControlChartParameters(Lambda: 1.5));
        results.AddRange(Shifts(10, _ => 0.8m, _ => 100));
        (await param.Should().ThrowAsync<ProductionRuleException>()).Which.Status.Should().Be(400);
    }

    [Fact]
    public async Task Service_TrendAndNgChart_OrderedByShift()
    {
        var (svc, _, results) = Create();
        results.AddRange(Shifts(12, i => 0.80m + (i % 2) * 0.02m, i => 100 + i));
        results.Reverse();

        var chart = await svc.TrendAsync(Station, Now.AddDays(-20), Now, "OEE", ControlChartParameters.Default);
        chart.StationCode.Should().Be("CNC-01");
        chart.Points.Should().HaveCount(12).And.BeInAscendingOrder(p => p.PeriodStartUtc);
        chart.Center.Should().BeApproximately(0.81, 1e-9);

        var ng = await svc.NgAsync(Station, Now.AddDays(-20), Now);
        ng.Points.Should().HaveCount(12);
        ng.Points[0].N.Should().Be(100);
    }

    [Fact]
    public async Task Scan_PublishesOeeDropAndNgSpike_OncePerShift()
    {
        var (svc, pub, results) = Create();
        // 11 ca ổn định rồi 1 ca OEE sụt mạnh, NG tăng vọt.
        results.AddRange(Shifts(12, i => i == 11 ? 0.30m : 0.80m + (i % 2) * 0.01m, _ => 200, i => i == 11 ? 60 : 2));

        (await svc.ScanAsync()).Should().Be(2);
        var alarms = pub.Messages.OfType<SpcTrendAlarmEvent>().ToList();
        alarms.Should().ContainSingle(a => a.ChartType == "EWMA" && a.Metric == "oee" && a.Direction == "Down");
        alarms.Should().ContainSingle(a => a.ChartType == "P" && a.Metric == "ng_rate" && a.Direction == "Up");
        alarms.Should().OnlyContain(a => a.CharacteristicId == Guid.Empty && a.StationCode == "CNC-01");

        (await svc.ScanAsync()).Should().Be(0, "chống phát lặp cùng ca");
    }

    [Fact]
    public async Task Scan_StableProcess_NoAlarm()
    {
        var (svc, pub, results) = Create();
        results.AddRange(Shifts(15, i => 0.80m + (i % 3) * 0.01m, _ => 200, _ => 2));

        (await svc.ScanAsync()).Should().Be(0);
        pub.Messages.Should().BeEmpty();
    }

    private static IEnumerable<OeeResult> Shifts(int count, Func<int, decimal> oee, Func<int, decimal> produced, Func<int, decimal>? ng = null)
    {
        for (var i = 0; i < count; i++)
        {
            var start = Now.AddHours(-8 * (count - i) - 1);
            var qty = produced(i);
            yield return new OeeResult
            {
                Id = Guid.NewGuid(),
                StationId = Station,
                ShiftConfigId = Guid.NewGuid(),
                ShiftCode = $"S{i % 3 + 1}",
                ShiftDate = DateOnly.FromDateTime(start.UtcDateTime),
                PeriodStartUtc = start,
                PeriodEndUtc = start.AddHours(8),
                Oee = oee(i),
                ProducedQty = qty,
                GoodQty = qty - (ng?.Invoke(i) ?? 0)
            };
        }
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Publisher : IAlertPublisher
    {
        public readonly List<object> Messages = new();
        public Task PublishAsync<T>(T message, CancellationToken ct = default) where T : class
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private static (ControlChartService Svc, Publisher Pub, List<OeeResult> Results) Create()
    {
        var results = new List<OeeResult>();
        var master = new Mock<IOeeMasterDirectory>();
        master.Setup(m => m.GetStationsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[]
        {
            new StationInfo(Station, "CNC-01", "CNC 01", null, EquipmentLevel.WorkCenter, true)
        });
        var repo = new Mock<IOeeResultRepository>();
        repo.Setup(o => o.QueryAsync(It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => results.ToList());
        var pub = new Publisher();
        var svc = new ControlChartService(master.Object, repo.Object, pub, new AlertDedup(), new Clock(), NullLogger<ControlChartService>.Instance);
        return (svc, pub, results);
    }
}
