using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using ProductionService.Application.Configuration;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R44;

/// <summary>R44 — MRP đa cấp (có UseType/alternate R46) + lập lịch hữu hạn năng lực theo ca + Gantt.</summary>
public class R44SchedulingMrpTests
{
    private static readonly DateTimeOffset Day = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(int hour, int minute = 0, int day = 0) => Day.AddDays(day).AddHours(hour).AddMinutes(minute);

    // ── MRP đa cấp ──────────────────────────────────────────────────────────
    private static (MrpService service, Dictionary<Guid, BomInfo> boms, Dictionary<Guid, decimal> stock, List<MrpRun> runs) Mrp()
    {
        var boms = new Dictionary<Guid, BomInfo>();
        var stock = new Dictionary<Guid, decimal>();
        var runs = new List<MrpRun>();
        var bomClient = new Mock<IBomCatalogClient>();
        bomClient.Setup(c => c.GetActiveBomAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => boms.TryGetValue(id, out var b) ? b : null);
        var stockClient = new Mock<IStockLevelClient>();
        stockClient.SetupGet(c => c.IsConfigured).Returns(true);
        stockClient.Setup(c => c.GetAvailableAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => stock.TryGetValue(id, out var v) ? v : 0m);
        var runRepo = new Mock<IMrpRunRepository>();
        runRepo.Setup(r => r.CreateAsync(It.IsAny<MrpRun>(), It.IsAny<CancellationToken>()))
            .Callback<MrpRun, CancellationToken>((run, _) => runs.Add(run))
            .Returns(Task.CompletedTask);
        var service = new MrpService(runRepo.Object, Mock.Of<IProductionOrderRepository>(), bomClient.Object, stockClient.Object,
            Options.Create(new MrpOptions()));
        return (service, boms, stock, runs);
    }

    private static RunMrpRequestDto Demand(params (Guid part, decimal qty)[] items) => new()
    {
        Items = items.Select(i => new MrpDemandItemDto { PartId = i.part.ToString("D"), Quantity = i.qty }).ToList()
    };

    [Fact]
    public async Task Mrp_Explodes_Three_Levels_And_Suggests_Make_For_Semi_Finished()
    {
        var (service, boms, stock, _) = Mrp();
        Guid fg = Guid.NewGuid(), semi = Guid.NewGuid(), resin = Guid.NewGuid(), runner = Guid.NewGuid();
        boms[fg] = new BomInfo(Guid.NewGuid(), new[] { new BomComponent(semi, 2m, 0m) });
        boms[semi] = new BomInfo(Guid.NewGuid(), new[]
        {
            new BomComponent(resin, 3m, 10m),
            new BomComponent(runner, 0.2m, 0m, UseType: "ByProduct")
        });
        stock[semi] = 5;

        var (run, error) = await service.RunAsync(Demand((fg, 10)), "tester");

        error.Should().BeNull();
        run!.Suggestions.Should().HaveCount(3);
        var semiMake = run.Suggestions.Single(s => s.PartId == semi.ToString("D"));
        semiMake.Type.Should().Be(nameof(SuggestionType.Make));
        semiMake.GrossRequirement.Should().Be(20);
        semiMake.AvailableStock.Should().Be(5);
        semiMake.NetRequirement.Should().Be(15);
        var resinBuy = run.Suggestions.Single(s => s.PartId == resin.ToString("D"));
        resinBuy.Type.Should().Be(nameof(SuggestionType.Purchase));
        resinBuy.NetRequirement.Should().Be(15m * 3m * 1.1m);
        run.Suggestions.Should().NotContain(s => s.PartId == runner.ToString("D"), "phụ phẩm không tạo nhu cầu");
    }

    [Fact]
    public async Task Mrp_Shares_Stock_Across_Demands_And_Uses_Primary_Alternate()
    {
        var (service, boms, stock, _) = Mrp();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), shared = Guid.NewGuid(), primary = Guid.NewGuid(), alternate = Guid.NewGuid();
        boms[a] = new BomInfo(Guid.NewGuid(), new[]
        {
            new BomComponent(shared, 1m, 0m),
            new BomComponent(alternate, 1m, 0m, AlternateGroup: "RESIN", Position: 2),
            new BomComponent(primary, 1m, 0m, AlternateGroup: "RESIN", Position: 1)
        });
        boms[b] = new BomInfo(Guid.NewGuid(), new[] { new BomComponent(shared, 1m, 0m) });
        stock[shared] = 12;

        var (run, _) = await service.RunAsync(Demand((a, 10), (b, 10)), "tester");

        var sharedBuy = run!.Suggestions.Single(s => s.PartId == shared.ToString("D"));
        // Nhu cầu A (10) dùng 10/12 tồn; nhu cầu B (10) chỉ còn 2 → thiếu 8. Nếu đếm trùng tồn sẽ không có đề xuất.
        sharedBuy.GrossRequirement.Should().Be(10);
        sharedBuy.AvailableStock.Should().Be(2, "tồn chỉ được dùng một lần cho hai nhu cầu");
        sharedBuy.NetRequirement.Should().Be(8);
        run.Suggestions.Should().Contain(s => s.PartId == primary.ToString("D"));
        run.Suggestions.Should().NotContain(s => s.PartId == alternate.ToString("D"));
    }

    [Fact]
    public async Task Mrp_Cyclic_Bom_Fails_Run()
    {
        var (service, boms, _, _) = Mrp();
        Guid x = Guid.NewGuid(), y = Guid.NewGuid();
        boms[x] = new BomInfo(Guid.NewGuid(), new[] { new BomComponent(y, 1m, 0m) });
        boms[y] = new BomInfo(Guid.NewGuid(), new[] { new BomComponent(x, 1m, 0m) });

        var (run, _) = await service.RunAsync(Demand((x, 1)), "tester");

        run!.Status.Should().Be(nameof(MrpRunStatus.Failed));
        run.Error.Should().Contain("vòng lặp");
    }

    // ── Lập lịch hữu hạn năng lực ──────────────────────────────────────────
    private static readonly Guid Molding = Guid.NewGuid(), Assembly = Guid.NewGuid();

    private static ShiftWindow Shift(int day) => new(Guid.NewGuid(), "CA1", DateOnly.FromDateTime(Day.AddDays(day).UtcDateTime),
        At(8, day: day), At(17, day: day), new[]
        {
            new BreakWindow(At(12, day: day), At(13, day: day), IsPlannedDowntime: true),
            new BreakWindow(At(15, day: day), At(15, 10, day), IsPlannedDowntime: false)
        });

    private static IReadOnlyDictionary<Guid, IReadOnlyList<TimeInterval>> Calendar(int days)
    {
        var windows = Enumerable.Range(0, days).Select(Shift).ToList();
        var free = FiniteCapacityScheduler.FromShiftWindows(windows);
        return new Dictionary<Guid, IReadOnlyList<TimeInterval>> { [Molding] = free, [Assembly] = free };
    }

    [Fact]
    public void Shift_Windows_Exclude_Only_Planned_Breaks()
    {
        var free = FiniteCapacityScheduler.FromShiftWindows(new[] { Shift(0) });

        free.Should().Equal(new TimeInterval(At(8), At(12)), new TimeInterval(At(13), At(17)));
    }

    [Fact]
    public void Scheduler_Respects_Priority_Precedence_And_Splits_Over_Break()
    {
        var urgent = new ScheduleJob(Guid.NewGuid(), "WO-2", 1, At(23), new[]
        {
            new ScheduleOperation(10, Molding, 300), new ScheduleOperation(20, Assembly, 60)
        });
        var normal = new ScheduleJob(Guid.NewGuid(), "WO-1", 3, At(12, day: 1), new[] { new ScheduleOperation(10, Molding, 120) });

        var result = FiniteCapacityScheduler.Schedule(new[] { normal, urgent }, Calendar(2), At(8));

        var first = result.Single(j => j.OrderNo == "WO-2");
        first.Segments.Where(s => s.StepNo == 10).Select(s => (s.StartUtc, s.EndUtc))
            .Should().Equal((At(8), At(12)), (At(13), At(14)));
        first.Segments.Single(s => s.StepNo == 20).StartUtc.Should().Be(At(14), "bước sau chờ bước trước xong");
        first.IsLate.Should().BeFalse();

        var second = result.Single(j => j.OrderNo == "WO-1");
        second.StartUtc.Should().Be(At(14), "máy ép bận tới 14:00 bởi lệnh ưu tiên cao");
        second.EndUtc.Should().Be(At(16));
    }

    [Fact]
    public void Scheduler_Flags_Late_And_Reports_No_Capacity_Without_Consuming_Time()
    {
        var late = new ScheduleJob(Guid.NewGuid(), "WO-LATE", 1, At(10), new[] { new ScheduleOperation(10, Molding, 180) });
        var huge = new ScheduleJob(Guid.NewGuid(), "WO-HUGE", 2, null, new[]
        {
            new ScheduleOperation(10, Assembly, 60), new ScheduleOperation(20, Molding, 10_000)
        });
        var small = new ScheduleJob(Guid.NewGuid(), "WO-SMALL", 3, null, new[] { new ScheduleOperation(10, Assembly, 30) });
        var noStation = new ScheduleJob(Guid.NewGuid(), "WO-NOST", 3, null, new[] { new ScheduleOperation(10, null, 30) });

        var result = FiniteCapacityScheduler.Schedule(new[] { late, huge, small, noStation }, Calendar(1), At(8));

        result.Single(j => j.OrderNo == "WO-LATE").IsLate.Should().BeTrue();
        result.Single(j => j.OrderNo == "WO-HUGE").UnscheduledReason.Should().Be($"{FiniteCapacityScheduler.NoCapacity}:20");
        result.Single(j => j.OrderNo == "WO-SMALL").StartUtc.Should().Be(At(8), "lệnh không xếp được không giữ chỗ máy lắp ráp");
        result.Single(j => j.OrderNo == "WO-NOST").UnscheduledReason.Should().StartWith(FiniteCapacityScheduler.StepWithoutStation);
    }

    [Fact]
    public void Operation_Minutes_Include_Setup_And_Yield()
    {
        var step = new RoutingStepInfo(Guid.NewGuid(), 10, Guid.NewGuid(), Molding, SetupTimeMinutes: 30, CycleTimeSeconds: 60, YieldPercent: 80);

        ScheduleService.OperationMinutes(step, step.CycleTimeSeconds, 80).Should().Be(30 + 100);
    }

    [Fact]
    public async Task Auto_Schedule_Apply_Writes_Slots_And_Planned_Start_And_Uses_Pri_Fallback()
    {
        var order = new ProductionOrder
        {
            Id = Guid.NewGuid(), OrderNo = "WO-9", PartId = Guid.NewGuid(), Quantity = 120, GoodQty = 0,
            RoutingId = Guid.NewGuid(), Priority = 2, DueDateUtc = At(18), Status = ProductionOrderStatus.Released
        };
        var noRouting = new ProductionOrder { Id = Guid.NewGuid(), OrderNo = "WO-10", Status = ProductionOrderStatus.Planned };
        var slots = new List<ScheduleSlot>();

        var slotRepo = new Mock<IScheduleSlotRepository>();
        slotRepo.Setup(r => r.GetByProductionOrderAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ScheduleSlot>());
        slotRepo.Setup(r => r.GetByStationAsync(Molding, It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new ScheduleSlot { StationId = Molding, StartUtc = At(8), EndUtc = At(9) } });
        slotRepo.Setup(r => r.CreateAsync(It.IsAny<ScheduleSlot>(), It.IsAny<CancellationToken>()))
            .Callback<ScheduleSlot, CancellationToken>((s, _) => slots.Add(s)).Returns(Task.CompletedTask);

        var orderRepo = new Mock<IProductionOrderRepository>();
        orderRepo.Setup(r => r.GetAllAsync(It.IsAny<ProductionOrderStatus?>(), null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProductionOrderStatus? st, string? _, string? _, CancellationToken _) =>
                new[] { order, noRouting }.Where(o => o.Status == st).ToList());
        orderRepo.Setup(r => r.UpdateAsync(It.IsAny<ProductionOrder>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var routing = new Mock<IRoutingClient>();
        routing.SetupGet(r => r.IsConfigured).Returns(true);
        routing.Setup(r => r.GetStepsAsync(order.RoutingId!.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new RoutingStepInfo(Guid.NewGuid(), 10, Guid.NewGuid(), Molding, SetupTimeMinutes: 20) });

        var master = new Mock<IOeeMasterDirectory>();
        master.Setup(m => m.GetPlannedWindowsAsync(Molding, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Shift(0) });
        master.Setup(m => m.GetPriSecAsync(Molding, order.PartId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(60m);

        var service = new ScheduleService(slotRepo.Object, orderRepo.Object, routing.Object, master.Object);
        var result = await service.AutoScheduleAsync(new AutoScheduleRequestDto { FromUtc = At(7), HorizonDays = 1, Apply = true });

        // 20' setup + 120 × 60 s = 140'; máy ép bận 08–09 → 09:00–11:20.
        var scheduled = result.Orders.Single(o => o.OrderNo == "WO-9");
        scheduled.PlannedStartUtc.Should().Be(At(9));
        scheduled.PlannedEndUtc.Should().Be(At(11, 20));
        result.Orders.Single(o => o.OrderNo == "WO-10").UnscheduledReason.Should().Be("NO_ROUTING");
        var (start, end) = (At(9), At(11, 20));
        slots.Should().ContainSingle(s => s.StationId == Molding && s.StartUtc == start && s.EndUtc == end);
        order.PlannedStartUtc.Should().Be(At(9));
        result.Bars.Single().SlotId.Should().NotBeNull();
    }

    [Fact]
    public async Task Capacity_Uses_Shift_Hours_When_Calendar_Exists()
    {
        var slotRepo = new Mock<IScheduleSlotRepository>();
        slotRepo.Setup(r => r.GetByStationAsync(Molding, It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new ScheduleSlot { StationId = Molding, StartUtc = At(11), EndUtc = At(14) } });
        var master = new Mock<IOeeMasterDirectory>();
        master.Setup(m => m.GetPlannedWindowsAsync(Molding, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Shift(0) });
        var service = new ScheduleService(slotRepo.Object, Mock.Of<IProductionOrderRepository>(), null, master.Object);

        var capacity = await service.GetCapacityAsync(Molding.ToString("D"), At(0), At(24));

        capacity!.ShiftBased.Should().BeTrue();
        capacity.TotalHours.Should().Be(8);
        capacity.BookedHours.Should().Be(2, "giờ nghỉ trưa 12–13 không tính là đã đặt");
        capacity.AvailableHours.Should().Be(6);
    }
}
