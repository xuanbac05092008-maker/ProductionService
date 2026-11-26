using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using Xunit;

namespace ProductionService.Tests.R70;

public class R70AutomaticProductionReportTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 23, 4, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid();

    [Fact]
    public async Task Enabled_Machine_Reports_Plc_Delta_To_Running_Operation_And_Caps_Good_At_Plan()
    {
        var order = Order();
        var operation = Operation(order, OperationStatus.InProgress, planned: 11);
        var (service, execution) = Service(order, operation, enabled: true, machineCodes: ["IMM-01"]);
        var messageId = Guid.NewGuid();

        var result = await service.TryReportAsync("IMM-01", Station, new RunningOrderRef(order.Id, operation.Id),
            totalDelta: 110, rejectDelta: 2, messageId, At);

        result.Should().BeTrue();
        operation.GoodQty.Should().Be(11, "sản lượng tốt tự động không được vượt kế hoạch công đoạn");
        operation.ScrapQty.Should().Be(2);
        order.GoodQty.Should().Be(11, "công đoạn cuối là đầu ra của WO");
        execution.Verify(x => x.SaveAsync(order, It.IsAny<IEnumerable<ProductionOrderOperation>>(),
            It.Is<ProductionReport>(r => r.Source == ProductionReportSource.Auto
                && r.GoodQty == 11 && r.ScrapQty == 2 && r.ReportedByUserId == AutomaticProductionReportService.SystemUser),
            null, It.Is<IdempotencyRecord>(i => i.Key == messageId && i.Endpoint == AutomaticProductionReportService.Endpoint),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Pending_Operation_Is_Not_Auto_Reported()
    {
        var order = Order();
        var operation = Operation(order, OperationStatus.Pending, planned: 11);
        var (service, execution) = Service(order, operation, enabled: true, machineCodes: ["IMM-01"]);

        (await service.TryReportAsync("IMM-01", Station, new RunningOrderRef(order.Id, operation.Id), 3, 0,
            Guid.NewGuid(), At)).Should().BeFalse();

        execution.Verify(x => x.SaveAsync(It.IsAny<ProductionOrder>(), It.IsAny<IEnumerable<ProductionOrderOperation>>(),
            It.IsAny<ProductionReport>(), It.IsAny<ProductionReport>(), It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Disabled_Or_Not_Allowlisted_Machine_Is_Not_Auto_Reported()
    {
        var order = Order();
        var operation = Operation(order, OperationStatus.InProgress, planned: 11);
        var (service, execution) = Service(order, operation, enabled: true, machineCodes: ["IMM-02"]);

        (await service.TryReportAsync("IMM-01", Station, new RunningOrderRef(order.Id, operation.Id), 3, 0,
            Guid.NewGuid(), At)).Should().BeFalse();

        execution.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Replayed_Message_Does_Not_Create_Another_Report()
    {
        var order = Order();
        var operation = Operation(order, OperationStatus.InProgress, planned: 11);
        var (service, execution) = Service(order, operation, enabled: true, machineCodes: ["IMM-01"]);
        var messageId = Guid.NewGuid();
        execution.Setup(x => x.FindIdempotencyAsync(messageId, AutomaticProductionReportService.Endpoint,
                DateTimeOffset.MinValue, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyRecord { Key = messageId, Endpoint = AutomaticProductionReportService.Endpoint });

        (await service.TryReportAsync("IMM-01", Station, new RunningOrderRef(order.Id, operation.Id), 3, 0,
            messageId, At)).Should().BeFalse();

        execution.Verify(x => x.SaveAsync(It.IsAny<ProductionOrder>(), It.IsAny<IEnumerable<ProductionOrderOperation>>(),
            It.IsAny<ProductionReport>(), It.IsAny<ProductionReport>(), It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Count_Handler_Retries_Auto_Report_Even_When_Count_Message_Was_Already_Stored()
    {
        var counts = new Mock<IProductionCountRepository>();
        counts.Setup(x => x.AddAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<decimal>(), It.IsAny<decimal>(),
            ProductionCountSource.Auto, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var stations = new Mock<IStationDirectory>();
        stations.Setup(x => x.ResolveByEdgeCodeAsync("IMM-01", It.IsAny<CancellationToken>())).ReturnsAsync(Station);
        var run = new RunningOrderRef(Guid.NewGuid(), Guid.NewGuid());
        var resolver = new Mock<IRunningOrderResolver>();
        resolver.Setup(x => x.ResolveRunAsync(Station, At, It.IsAny<CancellationToken>())).ReturnsAsync(run);
        var reporter = new Mock<IAutomaticProductionReporter>();
        var service = new EquipmentStateService(Mock.Of<IEquipmentStateRepository>(), counts.Object, stations.Object,
            Mock.Of<ILossReasonDirectory>(), resolver.Object, new StaticOeeSettingsProvider(new OeeRuntimeOptions()),
            TimeProvider.System, NullLogger<EquipmentStateService>.Instance, automaticReporter: reporter.Object);
        var messageId = Guid.NewGuid();

        (await service.HandleCountAsync("IMM-01", At, 5, 1, messageId)).Should().BeFalse();

        reporter.Verify(x => x.TryReportAsync("IMM-01", Station, run, 5m, 1m, messageId, At, It.IsAny<CancellationToken>()), Times.Once);
    }

    private static ProductionOrder Order() => new()
    {
        Id = Guid.NewGuid(), OrderNo = "WO-PLC-01", PartId = Guid.NewGuid(), Quantity = 11,
        Status = ProductionOrderStatus.InProgress
    };

    private static ProductionOrderOperation Operation(ProductionOrder order, OperationStatus status, decimal planned) => new()
    {
        Id = Guid.NewGuid(), ProductionOrderId = order.Id, StepNo = 1, OperationId = Guid.NewGuid(), StationId = Station,
        PlannedQty = planned, Status = status, ActualStartUtc = status == OperationStatus.InProgress ? At.AddMinutes(-1) : null
    };

    private static (AutomaticProductionReportService Service, Mock<IWorkOrderExecutionRepository> Execution) Service(
        ProductionOrder order, ProductionOrderOperation operation, bool enabled, IEnumerable<string> machineCodes)
    {
        var orders = new Mock<IProductionOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id.ToString("D"), It.IsAny<CancellationToken>())).ReturnsAsync(order);
        var execution = new Mock<IWorkOrderExecutionRepository>();
        execution.Setup(x => x.GetOperationsAsync(order.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ProductionOrderOperation> { operation });
        var options = new AutomaticProductionReportOptions
        {
            Enabled = enabled,
            MachineCodes = new HashSet<string>(machineCodes, StringComparer.OrdinalIgnoreCase)
        };
        return (new AutomaticProductionReportService(orders.Object, execution.Object, options,
            NullLogger<AutomaticProductionReportService>.Instance), execution);
    }
}
