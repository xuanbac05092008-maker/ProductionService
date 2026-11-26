using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R18;

/// <summary>R18 — PR22 Pareto tổn thất (khớp PDOT + ADOT + AUST), PR23 điểm nghẽn.</summary>
public class R18LossAnalysisTests
{
    private static readonly Guid Line = Guid.NewGuid(), M1 = Guid.NewGuid(), M2 = Guid.NewGuid(), Shift = Guid.NewGuid();
    private static readonly Guid Jam = Guid.NewGuid(), NoOrder = Guid.NewGuid();
    private static readonly DateTimeOffset Day0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset T(int h, int m = 0) => Day0.AddHours(h).AddMinutes(m);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Day0.AddDays(2);
    }

    private sealed class Master : IOeeMasterDirectory
    {
        public Task<IReadOnlyList<StationInfo>> GetStationsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StationInfo>>(new[]
        {
            new StationInfo(Line, "L1", "Line 1", null, EquipmentLevel.ProductionLine, false),
            new StationInfo(M1, "M1", "Máy 1", Line, EquipmentLevel.WorkCenter, true),
            new StationInfo(M2, "M2", "Máy 2", Line, EquipmentLevel.WorkCenter, true)
        });

        /// <summary>Ca 06:00–14:00 ngày 05/10, nghỉ trưa 12:00–12:30.</summary>
        public Task<IReadOnlyList<ShiftWindow>> GetPlannedWindowsAsync(Guid stationId, DateOnly from, DateOnly to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ShiftWindow>>(new[]
            {
                new ShiftWindow(Shift, "A", new DateOnly(2026, 10, 5), T(6), T(14), new[] { new BreakWindow(T(12), T(12, 30), true) })
            });

        public Task<decimal?> GetPriSecAsync(Guid stationId, Guid partId, DateOnly at, CancellationToken ct = default) => Task.FromResult<decimal?>(null);
    }

    private static EquipmentStateEvent Ev(Guid station, EquipmentState s, DateTimeOffset from, DateTimeOffset to, Guid? reason = null)
        => new() { Id = Guid.NewGuid(), StationId = station, State = s, StartedAtUtc = from, EndedAtUtc = to, LossReasonId = reason };

    private static OeeService Create()
    {
        var events = new[]
        {
            // M1: dừng 60' (kẹt phôi), setup 30', chờ 30' có lý do kế hoạch, nghỉ trưa 30'
            Ev(M1, EquipmentState.Running, T(6), T(8)), Ev(M1, EquipmentState.Down, T(8), T(9), Jam), Ev(M1, EquipmentState.Setup, T(9), T(9, 30)),
            Ev(M1, EquipmentState.Idle, T(9, 30), T(10), NoOrder), Ev(M1, EquipmentState.Running, T(10), T(14)),
            // M2: dừng 60' chưa gán
            Ev(M2, EquipmentState.Down, T(6), T(7), SystemLossReasons.Unassigned), Ev(M2, EquipmentState.Running, T(7), T(14))
        };
        var repo = new Mock<IEquipmentStateRepository>();
        repo.Setup(e => e.QueryAsync(It.IsAny<Guid?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), null, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid? s, DateTimeOffset f, DateTimeOffset t, EquipmentState? _, bool _, CancellationToken _) => events.Where(e => e.StationId == s).ToList());
        var reasons = new Mock<ILossReasonDirectory>();
        reasons.Setup(r => r.GetAsync(Jam, It.IsAny<CancellationToken>())).ReturnsAsync(new LossReasonInfo(Jam, LossCategory.Breakdown, true, true, false, "JAM", "Kẹt phôi"));
        reasons.Setup(r => r.GetAsync(NoOrder, It.IsAny<CancellationToken>())).ReturnsAsync(new LossReasonInfo(NoOrder, LossCategory.PlannedStop, true, true, true, "NO_ORDER", "Không có đơn"));
        reasons.Setup(r => r.GetAsync(SystemLossReasons.Unassigned, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LossReasonInfo(SystemLossReasons.Unassigned, LossCategory.Breakdown, false, true, false, "UNASSIGNED", "Chưa gán"));
        var exec = new Mock<IWorkOrderExecutionRepository>();
        exec.Setup(x => x.GetStationReportsAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ProductionReport>());
        var counts = new Mock<IProductionCountRepository>();
        counts.Setup(c => c.QueryAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ProductionCount>());
        return new OeeService(new Master(), Mock.Of<IOeeResultRepository>(), repo.Object, counts.Object, exec.Object, Mock.Of<IProductionOrderRepository>(),
            reasons.Object, new StaticOeeSettingsProvider(new OeeRuntimeOptions()), new OeeRecalcQueue(), new Clock(), NullLogger<OeeService>.Instance);
    }

    [Fact]
    public async Task Pareto_ByCategory_TotalEqualsPdotPlusAdotPlusAust()
    {
        var svc = Create();
        var rows = await svc.LossesAsync(Day0, Day0.AddDays(1), null, Line, "Category");

        var window = new ShiftWindow(Shift, "A", new DateOnly(2026, 10, 5), T(6), T(14), new[] { new BreakWindow(T(12), T(12, 30), true) });
        var elements = 0;
        foreach (var m in new[] { M1, M2 })
        {
            var r = (await svc.CalculateAsync(m, window)).Result;
            elements += r.PdotSec + r.AdotSec + r.AustSec;
        }
        rows.Sum(r => r.DurationSec).Should().Be(elements);

        rows.Select(r => r.Key).Should().Equal("Breakdown", "PlannedStop", "SetupAdjustment");
        rows[0].DurationSec.Should().Be(7200, "M1 kẹt phôi 60' + M2 chưa gán 60'");
        rows[1].DurationSec.Should().Be(1800 + 1800 + 1800, "chờ có lý do kế hoạch + 2 lần nghỉ trưa");
        rows[0].PctOfPbt.Should().Be(Math.Round(7200m / (25200 + 27000), 4));
    }

    [Fact]
    public async Task Pareto_ByReason_AndByStation()
    {
        var svc = Create();
        var byReason = await svc.LossesAsync(Day0, Day0.AddDays(1), null, Line, "Reason");
        byReason.Should().Contain(r => r.Label == "Kẹt phôi" && r.DurationSec == 3600 && r.LossCategory == "Breakdown");
        byReason.Should().Contain(r => r.Key == "PLANNED_BREAK" && r.Label == "Nghỉ theo kế hoạch" && r.Occurrences == 2);

        var byStation = await svc.LossesAsync(Day0, Day0.AddDays(1), null, Line, "Station");
        byStation.Select(r => r.Label).Should().Equal("M1", "M2");
        byStation[0].DurationSec.Should().Be(3600 + 1800 + 1800 + 1800);
    }

    [Fact]
    public async Task Bottlenecks_RankByUnplannedLoss_WithTopReason()
    {
        var list = await Create().BottlenecksAsync(Line, Day0, Day0.AddDays(1));
        list.Select(b => (b.StationCode, b.Rank)).Should().Equal(("M1", 1), ("M2", 2));
        list[0].TopLossReason.Should().Be("Kẹt phôi");
        (list[0].AdotSec, list[0].AustSec).Should().Be((3600, 1800));
        list[1].TopLossReason.Should().Be("Chưa gán");
    }

    [Fact]
    public async Task Validation()
    {
        var svc = Create();
        (await FluentActions.Awaiting(() => svc.LossesAsync(Day0, Day0.AddDays(1), null, null, "Shift")).Should().ThrowAsync<ProductionRuleException>())
            .Which.Code.Should().Be(OeeErrorCodes.InvalidGroupBy);
        (await FluentActions.Awaiting(() => svc.BottlenecksAsync(null, Day0, Day0.AddDays(94))).Should().ThrowAsync<ProductionRuleException>())
            .Which.Code.Should().Be(OeeErrorCodes.RangeTooLarge);
    }

    [Fact]
    public void Endpoints_RequireOeeRead()
    {
        foreach (var m in new[] { nameof(OeeController.Losses), nameof(OeeController.Bottlenecks) })
            typeof(OeeController).GetMethod(m)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(ProductionPermissions.OeeRead);
    }
}
