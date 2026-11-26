using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R15;

/// <summary>R15 — PR10 ngữ cảnh terminal; Idempotency-Key cho PR13, PR15, PR16 (hàng đợi ngoại tuyến).</summary>
public class R15TerminalTests
{
    private static readonly Guid Station = Guid.NewGuid(), Shift = Guid.NewGuid(), Order = Guid.NewGuid(), Breakdown = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 9, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Master : IOeeMasterDirectory
    {
        public Task<IReadOnlyList<StationInfo>> GetStationsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StationInfo>>(new[] { new StationInfo(Station, "CNC-01", "CNC 01", null, EquipmentLevel.WorkCenter, true) });
        public Task<IReadOnlyList<ShiftWindow>> GetPlannedWindowsAsync(Guid stationId, DateOnly from, DateOnly to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ShiftWindow>>(new[] { new ShiftWindow(Shift, "A", new DateOnly(2026, 10, 5), Now.AddHours(-3), Now.AddHours(5), Array.Empty<BreakWindow>()) });
        public Task<decimal?> GetPriSecAsync(Guid stationId, Guid partId, DateOnly at, CancellationToken ct = default) => Task.FromResult<decimal?>(30m);
    }

    /// <summary>Kho event/sản lượng/khóa idempotency trong bộ nhớ.</summary>
    private sealed class Store : IEquipmentStateRepository, IProductionCountRepository
    {
        public readonly List<EquipmentStateEvent> Events = new();
        public readonly List<ProductionCount> Counts = new();

        public Task<List<EquipmentStateEvent>> GetFromAsync(Guid stationId, DateTimeOffset from, CancellationToken ct = default)
            => Task.FromResult(Events.Where(e => e.StationId == stationId).ToList());
        public Task<IReadOnlyList<EquipmentStateEvent>> QueryAsync(Guid? stationId, DateTimeOffset from, DateTimeOffset to, EquipmentState? state, bool unassignedOnly, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EquipmentStateEvent>>(Events.Where(e => e.StartedAtUtc < to && (e.EndedAtUtc ?? to) > from).ToList());
        public Task<IReadOnlyList<EquipmentStateEvent>> GetOpenAsync(IReadOnlyCollection<Guid>? stationIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EquipmentStateEvent>>(Events.Where(e => e.IsOpen).ToList());
        public Task<EquipmentStateEvent?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Events.FirstOrDefault(e => e.Id == id));
        public Task SaveAsync(IEnumerable<EquipmentStateEvent> added, CancellationToken ct = default)
        {
            foreach (var e in added) if (!Events.Contains(e)) Events.Add(e);
            return Task.CompletedTask;
        }

        public Task<bool> AddAsync(Guid stationId, DateTimeOffset bucketStartUtc, decimal totalDelta, decimal rejectDelta, ProductionCountSource source, Guid? productionOrderId, Guid? messageId, CancellationToken ct = default)
        {
            Counts.Add(new ProductionCount { StationId = stationId, BucketStartUtc = bucketStartUtc, TotalQty = totalDelta, RejectQty = rejectDelta, Source = source, ProductionOrderId = productionOrderId });
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<ProductionCount>> QueryAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionCount>>(Counts.ToList());
    }

    private static Mock<IWorkOrderExecutionRepository> Execution(List<IdempotencyRecord>? keys = null)
    {
        keys ??= new();
        var exec = new Mock<IWorkOrderExecutionRepository>();
        exec.Setup(x => x.GetStationReportsAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new ProductionReport { StationId = Station, ProductionOrderId = Order, ScrapQty = 3 } });
        exec.Setup(x => x.GetOperationsAsync(Order, It.IsAny<CancellationToken>())).ReturnsAsync(new[]
        {
            new ProductionOrderOperation { Id = Guid.NewGuid(), ProductionOrderId = Order, StepNo = 10, StationId = Station, Status = OperationStatus.Completed, PlannedQty = 100 },
            new ProductionOrderOperation { Id = Guid.NewGuid(), ProductionOrderId = Order, StepNo = 20, StationId = Station, Status = OperationStatus.Pending, PlannedQty = 100 }
        });
        exec.Setup(x => x.FindIdempotencyAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid k, string e, DateTimeOffset nb, CancellationToken _) => keys.FirstOrDefault(r => r.Key == k && r.Endpoint == e && r.CreatedAtUtc >= nb));
        exec.Setup(x => x.SaveIdempotencyAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .Callback<IdempotencyRecord, CancellationToken>((r, _) => keys.Add(r)).Returns(Task.CompletedTask);
        return exec;
    }

    private static TerminalService Terminal(Store store)
    {
        var running = new Mock<IRunningOrderResolver>();
        running.Setup(r => r.ResolveAsync(Station, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(Order);
        var orders = new Mock<IProductionOrderRepository>();
        orders.Setup(o => o.GetByIdAsync(Order.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProductionOrder { Id = Order, OrderNo = "WO-1", PartId = Guid.NewGuid(), Quantity = 500, GoodQty = 312, ScrapQty = 4, Status = ProductionOrderStatus.InProgress });
        var exec = Execution();
        var master = new Master();
        var oee = new OeeService(master, Mock.Of<IOeeResultRepository>(), store, store, exec.Object, orders.Object, Mock.Of<ILossReasonDirectory>(),
            new StaticOeeSettingsProvider(new OeeRuntimeOptions()), new OeeRecalcQueue(), new Clock(), NullLogger<OeeService>.Instance);
        return new TerminalService(master, store, running.Object, orders.Object, exec.Object, oee, new Clock());
    }

    [Fact]
    public async Task Context_AggregatesStateOrderShiftCountsAndUnassignedStops()
    {
        var store = new Store();
        store.Events.AddRange(new[]
        {
            new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddHours(-2), EndedAtUtc = Now.AddHours(-2).AddMinutes(4), LossReasonId = SystemLossReasons.Unassigned },
            new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Running, StartedAtUtc = Now.AddHours(-2).AddMinutes(4), EndedAtUtc = Now.AddMinutes(-10) },
            new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddMinutes(-10), LossReasonId = SystemLossReasons.Unassigned }
        });
        store.Counts.Add(new ProductionCount { StationId = Station, BucketStartUtc = Now.AddHours(-1), TotalQty = 50, Source = ProductionCountSource.Auto, ProductionOrderId = Order });

        var ctx = (await Terminal(store).GetContextAsync(Station))!;
        ctx.Station.Code.Should().Be("CNC-01");
        ctx.CurrentState!.State.Should().Be("Down");
        ctx.CurrentWorkOrder!.OrderNo.Should().Be("WO-1");
        ctx.CurrentOperation!.StepNo.Should().Be(20, "công đoạn đầu tiên chưa xong trên máy");
        ctx.Shift!.ShiftCode.Should().Be("A");
        (ctx.TodayCounts.Produced, ctx.TodayCounts.Good, ctx.TodayCounts.Scrap).Should().Be((50m, 47m, 3m));
        ctx.UnassignedStops.Should().HaveCount(2);
        ctx.UnassignedStops[0].DurationSec.Should().Be(240);
        ctx.UnassignedStops[1].DurationSec.Should().Be(600, "event đang mở tính tới hiện tại");
    }

    [Fact]
    public async Task Context_UnknownStation_ReturnsNull()
        => (await Terminal(new Store()).GetContextAsync(Guid.NewGuid())).Should().BeNull();

    // ── Idempotency (hàng đợi ngoại tuyến) ──
    private static EquipmentStateService States(Store store)
    {
        var reasons = new Mock<ILossReasonDirectory>();
        reasons.Setup(r => r.GetAsync(Breakdown, It.IsAny<CancellationToken>())).ReturnsAsync(new LossReasonInfo(Breakdown, LossCategory.Breakdown, true, true));
        return new EquipmentStateService(store, store, Mock.Of<IStationDirectory>(), reasons.Object, Mock.Of<IRunningOrderResolver>(),
            new StaticOeeSettingsProvider(new OeeRuntimeOptions()), new Clock(), NullLogger<EquipmentStateService>.Instance);
    }

    private static T WithHttp<T>(T controller) where T : ControllerBase
    {
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    [Fact]
    public async Task PR16_SameKey_CreatesCountOnce()
    {
        var store = new Store();
        var idem = new IdempotencyService(Execution().Object, new Clock());
        var controller = new ProductionCountsController(States(store), idem);
        var key = Guid.NewGuid();
        var request = new ManualCountRequest(Station, Now, 5, 0, null);

        (await controller.Manual(request, key, default)).Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(201);
        (await controller.Manual(request, key, default)).Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(201);
        store.Counts.Should().ContainSingle();
        await controller.Manual(request, Guid.NewGuid(), default);
        store.Counts.Should().HaveCount(2);
    }

    [Fact]
    public async Task PR15_SameKey_ReplaysFirstResponse()
    {
        var store = new Store();
        var controller = WithHttp(new EquipmentStatesController(States(store), new IdempotencyService(Execution().Object, new Clock())));
        var key = Guid.NewGuid();
        var request = new ManualStateRequest(Station, EquipmentState.Down, Now.AddHours(-1), Now.AddMinutes(-30), Breakdown, "kẹt phôi");

        var first = (ObjectResult)await controller.Manual(request, key, default);
        var again = (ContentResult)await controller.Manual(request, key, default);
        store.Events.Should().ContainSingle();
        again.StatusCode.Should().Be(201);
        again.Content.Should().Contain(((EquipmentStateDto)first.Value!).Id.ToString());
    }

    [Fact]
    public void Terminal_RequiresPermissionPolicy_AndIdempotencyHeaders()
    {
        typeof(TerminalController).GetMethod(nameof(TerminalController.Context))!.GetCustomAttribute<AuthorizeAttribute>()!.Policy
            .Should().Be(ProductionPermissions.EquipmentStateRead);
        foreach (var m in new[] { typeof(EquipmentStatesController).GetMethod(nameof(EquipmentStatesController.AssignReason))!,
                                  typeof(EquipmentStatesController).GetMethod(nameof(EquipmentStatesController.Manual))!,
                                  typeof(ProductionCountsController).GetMethod(nameof(ProductionCountsController.Manual))! })
            m.GetParameters().Should().Contain(p => p.GetCustomAttribute<FromHeaderAttribute>() != null
                                                    && p.GetCustomAttribute<FromHeaderAttribute>()!.Name == "Idempotency-Key", m.Name);
    }
}
