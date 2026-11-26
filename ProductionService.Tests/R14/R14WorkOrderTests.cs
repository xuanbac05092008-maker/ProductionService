using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Persistence;
using Xunit;

namespace ProductionService.Tests.R14;

/// <summary>R14 — WO thực tế: Hold/Resume, công đoạn, báo cáo sản lượng, hủy, idempotency, migration, phân quyền.</summary>
public class R14WorkOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid(), Defect = Guid.NewGuid();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    /// <summary>Kho giả dùng chung cho cả IProductionOrderRepository và IWorkOrderExecutionRepository.</summary>
    private sealed class Store : IProductionOrderRepository, IWorkOrderExecutionRepository
    {
        public readonly Dictionary<Guid, ProductionOrder> Orders = new();
        public readonly List<ProductionOrderOperation> Ops = new();
        public readonly List<ProductionReport> Reports = new();
        public readonly List<IdempotencyRecord> Keys = new();
        public int Saves;

        public Task<ProductionOrder?> GetByIdAsync(string id, CancellationToken ct = default)
            => Task.FromResult(Guid.TryParse(id, out var g) && Orders.TryGetValue(g, out var o) ? Clone(o) : null);
        public Task<IReadOnlyList<ProductionOrder>> GetAllAsync(ProductionOrderStatus? status, string? partId, string? search, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionOrder>>(Orders.Values.ToList());
        public Task CreateAsync(ProductionOrder model, CancellationToken ct = default)
        {
            model.Id = Guid.NewGuid();
            Orders[model.Id] = Clone(model);
            return Task.CompletedTask;
        }
        public Task<bool> UpdateAsync(ProductionOrder model, CancellationToken ct = default) { Orders[model.Id] = Clone(model); return Task.FromResult(true); }
        public Task<bool> SetStatusAsync(string id, ProductionOrderStatus status, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(true);
        public Task<int> CountCreatedTodayAsync(CancellationToken ct = default) => Task.FromResult(Orders.Count);

        public Task<IReadOnlyList<ProductionOrder>> QueryAsync(WorkOrderFilter filter, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionOrder>>(Orders.Values.ToList());
        public Task<IReadOnlyList<ProductionOrderOperation>> GetOperationsAsync(Guid orderId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionOrderOperation>>(Ops.Where(o => o.ProductionOrderId == orderId).OrderBy(o => o.StepNo).Select(Clone).ToList());
        public Task<IReadOnlyList<ProductionReport>> GetReportsAsync(Guid orderId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionReport>>(Reports.Where(r => r.ProductionOrderId == orderId).ToList());
        public Task<IReadOnlyList<ProductionReport>> GetStationReportsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionReport>>(Reports.Where(r => r.StationId == stationId && !r.IsVoided).ToList());
        public Task<ProductionReport?> GetReportAsync(Guid reportId, CancellationToken ct = default)
            => Task.FromResult(Reports.FirstOrDefault(r => r.Id == reportId) is { } r ? Clone(r) : null);

        public Task SaveAsync(ProductionOrder order, IEnumerable<ProductionOrderOperation>? operations = null, ProductionReport? newReport = null,
            ProductionReport? voidedReport = null, IdempotencyRecord? idempotency = null, CancellationToken ct = default)
        {
            Saves++;
            Orders[order.Id] = Clone(order);
            foreach (var op in operations ?? Enumerable.Empty<ProductionOrderOperation>())
            {
                Ops.RemoveAll(o => o.Id == op.Id);
                Ops.Add(Clone(op));
            }
            if (newReport is not null) Reports.Add(newReport);
            if (voidedReport is not null) Reports[Reports.FindIndex(r => r.Id == voidedReport.Id)] = voidedReport;
            if (idempotency is not null) Keys.Add(idempotency);
            return Task.CompletedTask;
        }

        public Task<IdempotencyRecord?> FindIdempotencyAsync(Guid key, string endpoint, DateTimeOffset notBeforeUtc, CancellationToken ct = default)
            => Task.FromResult(Keys.FirstOrDefault(k => k.Key == key && k.Endpoint == endpoint && k.CreatedAtUtc >= notBeforeUtc));
        public Task SaveIdempotencyAsync(IdempotencyRecord record, CancellationToken ct = default)
        {
            Keys.RemoveAll(k => k.Key == record.Key);
            Keys.Add(record);
            return Task.CompletedTask;
        }

        private static T Clone<T>(T x) where T : class => (T)typeof(T).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(x, null)!;
    }

    private sealed class Routing : IRoutingClient
    {
        public bool IsConfigured { get; set; } = true;
        public IReadOnlyList<RoutingStepInfo>? Steps = new[]
        {
            new RoutingStepInfo(Guid.NewGuid(), 20, Guid.NewGuid(), Station),
            new RoutingStepInfo(Guid.NewGuid(), 10, Guid.NewGuid(), Station)
        };
        public Task<IReadOnlyList<RoutingStepInfo>?> GetStepsAsync(Guid routingId, CancellationToken ct = default) => Task.FromResult(Steps);
    }

    private static (WorkOrderService Svc, Store Db, Clock Clock, Routing Routing) Create()
    {
        var db = new Store();
        var clock = new Clock();
        var routing = new Routing();
        return (new WorkOrderService(db, db, routing, clock, NullLogger<WorkOrderService>.Instance), db, clock, routing);
    }

    private static async Task<ProductionRuleException> Rule(Func<Task> act) => (await act.Should().ThrowAsync<ProductionRuleException>()).Which;

    private static async Task<string> InProgressOrder(WorkOrderService svc, bool withRouting = true)
    {
        var wo = (await svc.CreateAsync(new CreateProductionOrderRequestDto
        {
            PartId = Guid.NewGuid().ToString(), Quantity = 100, RoutingId = withRouting ? Guid.NewGuid().ToString() : null
        }, "planner"))!;
        await svc.ReleaseAsync(wo.Id, "planner");
        await svc.DispatchAsync(wo.Id);
        await svc.StartAsync(wo.Id);
        return wo.Id;
    }

    private static CreateProductionReportRequest Report(Guid? op, decimal good, decimal scrap = 0, decimal rework = 0, params ReportDefectDto[] defects)
        => new(op, Station, null, null, good, scrap, rework, null, defects.ToList(), null);

    // ── Tạo / sửa (PR2) ──
    [Fact]
    public async Task Create_DefaultsPriority3_AndValidatesPlanning()
    {
        var (svc, _, _, _) = Create();
        var wo = (await svc.CreateAsync(new CreateProductionOrderRequestDto { PartId = Guid.NewGuid().ToString(), Quantity = 5 }, "u1"))!;
        wo.Priority.Should().Be(3);
        wo.CreatedByUserId.Should().Be("u1");

        (await Rule(() => svc.CreateAsync(new CreateProductionOrderRequestDto { PartId = Guid.NewGuid().ToString(), Quantity = 5, Priority = 6 })))
            .Code.Should().Be(WorkOrderErrorCodes.InvalidPriority);
        (await Rule(() => svc.CreateAsync(new CreateProductionOrderRequestDto
        {
            PartId = Guid.NewGuid().ToString(), Quantity = 5, DueDateUtc = Now, PlannedStartUtc = Now.AddDays(1)
        }))).Code.Should().Be(WorkOrderErrorCodes.PlannedStartAfterDue);
    }

    // ── Vòng đời, release, start (quy tắc 13, 14) ──
    [Fact]
    public async Task Release_SnapshotsRoutingOrdered_AndStartSetsActualStartOnce()
    {
        var (svc, db, clock, _) = Create();
        var id = await InProgressOrder(svc);

        var ops = (await svc.GetOperationsAsync(id))!;
        ops.Select(o => o.StepNo).Should().Equal(10, 20);
        ops.Should().OnlyContain(o => o.PlannedQty == 100 && o.Status == "Pending");
        var wo = (await svc.GetByIdAsync(id))!;
        wo.ActualStartUtc.Should().Be(Now);
        wo.ReleasedByUserId.Should().Be("planner");

        clock.At = Now.AddHours(1);
        await svc.HoldAsync(id, "chờ vật tư");
        await svc.ResumeAsync(id);
        (await svc.GetByIdAsync(id))!.ActualStartUtc.Should().Be(Now, "không đổi sau lần start đầu");
    }

    [Fact]
    public async Task WorkflowApproval_ReleasesPlannedOrder_AndIsIdempotent()
    {
        var (svc, db, _, _) = Create();
        var order = (await svc.CreateAsync(new CreateProductionOrderRequestDto
        {
            PartId = Guid.NewGuid().ToString(), Quantity = 25
        }, "planner"))!;

        (await svc.ApplyApprovalStatusAsync(order.Id, "Completed"))!.Status.Should().Be("Released");
        var saves = db.Saves;
        (await svc.ApplyApprovalStatusAsync(order.Id, "Completed"))!.Status.Should().Be("Released");
        db.Saves.Should().Be(saves);
    }

    [Fact]
    public async Task Release_WithoutConfigService_CreatesNoOperations_RoutingMissing422()
    {
        var (svc, _, _, routing) = Create();
        routing.IsConfigured = false;
        var id = await InProgressOrder(svc);
        (await svc.GetOperationsAsync(id))!.Should().BeEmpty();

        var (svc2, _, _, routing2) = Create();
        routing2.Steps = null;
        var wo = (await svc2.CreateAsync(new CreateProductionOrderRequestDto { PartId = Guid.NewGuid().ToString(), Quantity = 1, RoutingId = Guid.NewGuid().ToString() }))!;
        (await Rule(() => svc2.ReleaseAsync(wo.Id))).Code.Should().Be(WorkOrderErrorCodes.RoutingNotFound);
    }

    [Fact]
    public async Task InvalidTransition_Returns422Code()
    {
        var (svc, _, _, _) = Create();
        var wo = (await svc.CreateAsync(new CreateProductionOrderRequestDto { PartId = Guid.NewGuid().ToString(), Quantity = 1 }))!;
        (await Rule(() => svc.StartAsync(wo.Id))).Code.Should().Be(WorkOrderErrorCodes.InvalidTransition);
        (await svc.StartAsync(Guid.NewGuid().ToString())).Should().BeNull("không tìm thấy → 404");
    }

    // ── Hold / Resume (PR3, PR4, quy tắc 15) ──
    [Fact]
    public async Task Hold_BlocksReportAndOperations_ResumeRestoresPreviousState()
    {
        var (svc, _, _, _) = Create();
        var id = await InProgressOrder(svc);
        var op = (await svc.GetOperationsAsync(id))![0];

        (await Rule(() => svc.HoldAsync(id, " "))).Code.Should().Be(WorkOrderErrorCodes.ReasonRequired);
        var held = (await svc.HoldAsync(id, "chờ vật tư"))!;
        held.Status.Should().Be("Held");
        held.HoldReason.Should().Be("chờ vật tư");

        (await Rule(() => svc.ReportAsync(id, Report(op.Id, 5), "op1", null))).Code.Should().Be(WorkOrderErrorCodes.WoNotActive);
        (await Rule(() => svc.ChangeOperationAsync(id, op.Id, WorkOrderService.OperationAction.Start))).Code.Should().Be(WorkOrderErrorCodes.WoNotInProgress);
        (await Rule(() => svc.HoldAsync(id, "lần 2"))).Code.Should().Be(WorkOrderErrorCodes.InvalidTransition);

        var resumed = (await svc.ResumeAsync(id))!;
        resumed.Status.Should().Be("InProgress");
        resumed.HoldReason.Should().BeNull();
        (await Rule(() => svc.ResumeAsync(id))).Code.Should().Be(WorkOrderErrorCodes.NotHeld);
    }

    [Theory]
    [InlineData(ProductionOrderStatus.Released)]
    [InlineData(ProductionOrderStatus.Dispatched)]
    public void Hold_FromReleasedOrDispatched_ResumesToSameState(ProductionOrderStatus from)
    {
        var o = new ProductionOrder { Status = from };
        WorkOrderRules.Hold(o, "x", Now);
        o.CanTransitionTo(ProductionOrderStatus.InProgress).Should().BeFalse("chỉ về trạng thái trước Hold");
        o.CanTransitionTo(ProductionOrderStatus.Cancelled).Should().BeTrue();
        WorkOrderRules.Resume(o, Now);
        o.Status.Should().Be(from);
    }

    [Theory]
    [InlineData(ProductionOrderStatus.Planned)]
    [InlineData(ProductionOrderStatus.Completed)]
    [InlineData(ProductionOrderStatus.Cancelled)]
    public void Hold_NotAllowed_FromInactiveStates(ProductionOrderStatus from)
        => new ProductionOrder { Status = from }.CanTransitionTo(ProductionOrderStatus.Held).Should().BeFalse();

    // ── Công đoạn (PR6) ──
    [Fact]
    public async Task Operations_RequirePreviousStepStarted_AndTrackTimes()
    {
        var (svc, _, clock, _) = Create();
        var id = await InProgressOrder(svc);
        var ops = (await svc.GetOperationsAsync(id))!;

        (await Rule(() => svc.ChangeOperationAsync(id, ops[1].Id, WorkOrderService.OperationAction.Start)))
            .Code.Should().Be(WorkOrderErrorCodes.PreviousStepNotStarted);
        (await svc.ChangeOperationAsync(id, ops[0].Id, WorkOrderService.OperationAction.Start))!.Status.Should().Be("InProgress");
        (await svc.ChangeOperationAsync(id, ops[0].Id, WorkOrderService.OperationAction.Pause))!.Status.Should().Be("Paused");
        (await svc.ChangeOperationAsync(id, ops[1].Id, WorkOrderService.OperationAction.Start))!.Status.Should().Be("InProgress");
        clock.At = Now.AddMinutes(30);
        var done = (await svc.ChangeOperationAsync(id, ops[0].Id, WorkOrderService.OperationAction.Complete))!;
        done.ActualStartUtc.Should().Be(Now);
        done.ActualEndUtc.Should().Be(Now.AddMinutes(30));
        (await svc.ChangeOperationAsync(id, Guid.NewGuid(), WorkOrderService.OperationAction.Start)).Should().BeNull();
    }

    [Fact]
    public async Task Complete_RequiresAllOperations_UnlessForce()
    {
        var (svc, _, _, _) = Create();
        var id = await InProgressOrder(svc);
        (await Rule(() => svc.CompleteAsync(id))).Code.Should().Be(WorkOrderErrorCodes.OperationsNotCompleted);
        (await svc.CompleteAsync(id, force: true))!.Status.Should().Be("Completed");

        var noRouting = await InProgressOrder(svc, withRouting: false);
        (await svc.CompleteAsync(noRouting))!.Status.Should().Be("Completed");
    }

    // ── Báo cáo (PR7, PR8) ──
    [Fact]
    public async Task Report_UpdatesOrderAndOperation_InOneSave_GoodOnlyFromLastStep()
    {
        var (svc, db, _, _) = Create();
        var id = await InProgressOrder(svc);
        var ops = (await svc.GetOperationsAsync(id))!;
        var saves = db.Saves;

        await svc.ReportAsync(id, Report(ops[0].Id, 90, 6, 4, new ReportDefectDto(Defect, 8)), "op1", null);
        (db.Saves - saves).Should().Be(1, "WO + công đoạn + báo cáo cùng một transaction");
        await svc.ReportAsync(id, Report(ops[1].Id, 85, 5), "op1", null);

        var wo = (await svc.GetByIdAsync(id))!;
        wo.GoodQty.Should().Be(85, "hàng tốt chỉ tính ở công đoạn cuối");
        wo.ScrapQty.Should().Be(11);
        wo.ReworkQty.Should().Be(4);
        wo.ProgressPct.Should().Be(85);
        var after = (await svc.GetOperationsAsync(id))!;
        after[0].GoodQty.Should().Be(90);
        after[1].ScrapQty.Should().Be(5);
        (await svc.GetReportsAsync(id))!.Should().HaveCount(2).And.Contain(r => r.Defects.Count == 1 && r.Defects[0].Qty == 8);
    }

    [Fact]
    public async Task Report_WoLevel_WhenNoRouting()
    {
        var (svc, _, _, _) = Create();
        var id = await InProgressOrder(svc, withRouting: false);
        var r = (await svc.ReportAsync(id, Report(null, 10, 1), "op1", null))!;
        r.OperationId.Should().BeNull();
        r.StationId.Should().Be(Station);
        (await svc.GetByIdAsync(id))!.GoodQty.Should().Be(10);
    }

    [Fact]
    public async Task Report_ValidationErrors()
    {
        var (svc, _, _, _) = Create();
        var id = await InProgressOrder(svc, withRouting: false);
        (await Rule(() => svc.ReportAsync(id, Report(null, 0), "u", null))).Code.Should().Be(WorkOrderErrorCodes.ZeroQuantity);
        (await Rule(() => svc.ReportAsync(id, Report(null, -1, 2), "u", null))).Code.Should().Be(WorkOrderErrorCodes.InvalidQuantity);
        (await Rule(() => svc.ReportAsync(id, Report(null, 5, 1, 1, new ReportDefectDto(Defect, 3)), "u", null))).Code.Should().Be(WorkOrderErrorCodes.DefectQtyExceeds);
        (await Rule(() => svc.ReportAsync(id, new CreateProductionReportRequest(null, null, null, null, 1, 0, 0, null, null, null), "u", null)))
            .Code.Should().Be(WorkOrderErrorCodes.StationRequired);
        await FluentActions.Awaiting(() => svc.ReportAsync(id, Report(Guid.NewGuid(), 1), "u", null)).Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task Report_SameIdempotencyKey_ReturnsFirstResult_NoNewRecord()
    {
        var (svc, db, clock, _) = Create();
        var id = await InProgressOrder(svc, withRouting: false);
        var key = Guid.NewGuid();

        var first = (await svc.ReportAsync(id, Report(null, 10), "op1", key))!;
        var again = (await svc.ReportAsync(id, Report(null, 10), "op1", key))!;
        again.Id.Should().Be(first.Id);
        db.Reports.Should().ContainSingle();
        (await svc.GetByIdAsync(id))!.GoodQty.Should().Be(10);

        clock.At = Now.AddHours(25);
        (await svc.ReportAsync(id, Report(null, 10), "op1", key))!.Id.Should().NotBe(first.Id, "khóa quá 24 giờ hết hiệu lực");
    }

    // ── Hủy (PR9) ──
    [Fact]
    public async Task Void_ReversesTotals_OwnerOrManager_Within24h()
    {
        var (svc, _, clock, _) = Create();
        var id = await InProgressOrder(svc);
        var last = (await svc.GetOperationsAsync(id))![1];
        var r = (await svc.ReportAsync(id, Report(last.Id, 20, 2), "op1", null))!;

        (await Rule(() => svc.VoidReportAsync(r.Id, "nhập sai", "op2", isManager: false))).Status.Should().Be(403);
        (await Rule(() => svc.VoidReportAsync(r.Id, "", "op1", false))).Code.Should().Be(WorkOrderErrorCodes.ReasonRequired);
        (await svc.VoidReportAsync(r.Id, "nhập sai", "op1", false)).Should().BeTrue();

        var wo = (await svc.GetByIdAsync(id))!;
        (wo.GoodQty, wo.ScrapQty).Should().Be((0m, 0m));
        (await svc.GetOperationsAsync(id))![1].GoodQty.Should().Be(0);
        (await Rule(() => svc.VoidReportAsync(r.Id, "lại", "op1", false))).Status.Should().Be(409);

        var r2 = (await svc.ReportAsync(id, Report(last.Id, 5), "op1", null))!;
        clock.At = Now.AddHours(25);
        (await Rule(() => svc.VoidReportAsync(r2.Id, "muộn", "boss", isManager: true))).Code.Should().Be(WorkOrderErrorCodes.VoidWindowExpired);
        (await svc.VoidReportAsync(Guid.NewGuid(), "x", "op1", false)).Should().BeFalse();
    }

    // ── Migration ──
    public static IEnumerable<object[]> Providers() => new[] { new object[] { "SqlServer" }, new object[] { "Npgsql" } };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_SnapshotMatches_AndCreateR14Tables(string provider)
    {
        using ProductionDbContext ctx = provider == "SqlServer"
            ? new SqlServerProductionDbContextFactory().CreateDbContext(Array.Empty<string>())
            : new NpgsqlProductionDbContextFactory().CreateDbContext(Array.Empty<string>());
        var snapshot = ctx.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel m) snapshot = m.FinalizeModel();
        snapshot = ctx.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        ctx.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), ctx.GetService<IDesignTimeModel>().Model.GetRelationalModel())
            .Should().BeEmpty();

        var sql = ctx.GetService<IMigrator>().GenerateScript(fromMigration: ctx.Database.GetMigrations().Single(x => x.EndsWith("_AddEquipmentStateEvents")));
        foreach (var t in new[] { "production_order_operations", "production_reports", "production_report_defects", "idempotency_keys" })
            sql.Should().Contain(provider == "SqlServer" ? $"CREATE TABLE [{t}]" : $"CREATE TABLE {t} ");
        sql.Should().Contain("ck_production_orders_priority").And.Contain("ux_production_order_operations_order_step");
        sql.Should().MatchRegex(provider == "SqlServer" ? @"\[priority\] int NOT NULL DEFAULT 3" : @"priority integer NOT NULL DEFAULT 3", "WO cũ nhận priority 3");
    }

    // ── Phân quyền: mọi endpoint mới dùng policy permission ──
    [Fact]
    public void NewEndpoints_UsePermissionPolicies()
    {
        var names = new[] { "HoldAsync", "ResumeAsync", "GetOperationsAsync", "StartOperationAsync", "PauseOperationAsync", "CompleteOperationAsync", "ReportAsync", "GetReportsAsync" };
        foreach (var n in names)
            typeof(WorkOrdersController).GetMethod(n)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().NotBeNullOrEmpty(n);
        typeof(ProductionReportsController).GetMethod("VoidAsync")!.GetCustomAttribute<AuthorizeAttribute>()!.Policy
            .Should().Be(ProductionPermissions.ProductionReport);
        typeof(WorkOrdersController).GetMethod("HoldAsync")!.GetCustomAttribute<AuthorizeAttribute>()!.Policy
            .Should().Be(ProductionPermissions.WorkOrdersManage);
    }
}
