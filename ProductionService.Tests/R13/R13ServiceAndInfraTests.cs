using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Persistence;
using Xunit;

namespace ProductionService.Tests.R13;

/// <summary>R13 — service (ánh xạ máy, gán lý do, finalize, nhập tay, sản lượng), migration 2 provider, phân quyền.</summary>
public class R13ServiceAndInfraTests
{
    private static readonly Guid Station = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Events : IEquipmentStateRepository
    {
        public readonly List<EquipmentStateEvent> Items = new();
        public Task<List<EquipmentStateEvent>> GetFromAsync(Guid stationId, DateTimeOffset from, CancellationToken ct = default)
            => Task.FromResult(Items.Where(e => e.StationId == stationId && (e.EndedAtUtc == null || e.EndedAtUtc > from)).ToList());
        public Task<IReadOnlyList<EquipmentStateEvent>> QueryAsync(Guid? stationId, DateTimeOffset from, DateTimeOffset to, EquipmentState? state, bool unassignedOnly, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EquipmentStateEvent>>(Items.ToList());
        public Task<IReadOnlyList<EquipmentStateEvent>> GetOpenAsync(IReadOnlyCollection<Guid>? stationIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EquipmentStateEvent>>(Items.Where(e => e.IsOpen).ToList());
        public Task<EquipmentStateEvent?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Items.FirstOrDefault(e => e.Id == id));
        public Task SaveAsync(IEnumerable<EquipmentStateEvent> added, CancellationToken ct = default)
        {
            foreach (var e in added) if (!Items.Contains(e)) Items.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Counts : IProductionCountRepository
    {
        public readonly List<ProductionCount> Items = new();
        public Task<bool> AddAsync(Guid stationId, DateTimeOffset bucketStartUtc, decimal totalDelta, decimal rejectDelta, ProductionCountSource source, Guid? productionOrderId, Guid? messageId, CancellationToken ct = default)
        {
            Items.Add(new ProductionCount { StationId = stationId, BucketStartUtc = bucketStartUtc, TotalQty = totalDelta, RejectQty = rejectDelta, Source = source });
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<ProductionCount>> QueryAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionCount>>(Items.ToList());
    }

    private static readonly Guid Breakdown = Guid.NewGuid(), Setup = Guid.NewGuid(), NoManual = Guid.NewGuid();

    private static (EquipmentStateService Svc, Events Ev, Counts Cn) Create()
    {
        var ev = new Events();
        var cn = new Counts();
        var stations = new Mock<IStationDirectory>();
        stations.Setup(s => s.ResolveByEdgeCodeAsync("CNC01", It.IsAny<CancellationToken>())).ReturnsAsync(Station);
        var reasons = new Mock<ILossReasonDirectory>();
        reasons.Setup(r => r.GetAsync(Breakdown, It.IsAny<CancellationToken>())).ReturnsAsync(new LossReasonInfo(Breakdown, LossCategory.Breakdown, true, true));
        reasons.Setup(r => r.GetAsync(Setup, It.IsAny<CancellationToken>())).ReturnsAsync(new LossReasonInfo(Setup, LossCategory.SetupAdjustment, true, true));
        reasons.Setup(r => r.GetAsync(NoManual, It.IsAny<CancellationToken>())).ReturnsAsync(new LossReasonInfo(NoManual, LossCategory.Breakdown, false, true));
        var svc = new EquipmentStateService(ev, cn, stations.Object, reasons.Object, Mock.Of<IRunningOrderResolver>(),
            new StaticOeeSettingsProvider(new OeeRuntimeOptions { FinalizeAfterHours = 48 }), new FixedTime(), NullLogger<EquipmentStateService>.Instance);
        return (svc, ev, cn);
    }

    private static async Task<ProductionRuleException> Rule(Func<Task> act) => (await act.Should().ThrowAsync<ProductionRuleException>()).Which;

    [Fact]
    public async Task UnmappedMachine_IsSkipped_AndCounted()
    {
        var (svc, ev, _) = Create();
        var before = EquipmentStateService.UnmappedMachineTotal;
        (await svc.HandleStateChangedAsync("UNKNOWN", "Running", Now, Guid.NewGuid())).Should().BeFalse();
        EquipmentStateService.UnmappedMachineTotal.Should().BeGreaterThan(before);
        ev.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task EdgeMessages_BuildTimeline_AndReconnectRestoresPreviousState()
    {
        var (svc, ev, _) = Create();
        await svc.HandleStateChangedAsync("CNC01", "Running", Now.AddHours(-2), Guid.NewGuid());
        await svc.MarkOfflineAsync("CNC01", Now.AddHours(-1));
        await svc.MarkReconnectedAsync("CNC01", Now.AddMinutes(-30));

        ev.Items.OrderBy(e => e.StartedAtUtc).Select(e => e.State)
            .Should().Equal(EquipmentState.Running, EquipmentState.Offline, EquipmentState.Running);
        ev.Items.Single(e => e.State == EquipmentState.Offline).LossReasonId.Should().Be(SystemLossReasons.Offline);
    }

    [Fact]
    public async Task AssignReason_ChecksCategory_AndFinalization()
    {
        var (svc, ev, _) = Create();
        var recent = new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddHours(-2), EndedAtUtc = Now.AddHours(-1) };
        var old = new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddDays(-5), EndedAtUtc = Now.AddDays(-5).AddHours(1) };
        ev.Items.AddRange(new[] { recent, old });

        (await svc.AssignReasonAsync(recent.Id, Breakdown, "kẹt phôi", "u1", false))!.LossReasonId.Should().Be(Breakdown);
        (await Rule(() => svc.AssignReasonAsync(recent.Id, Setup, null, "u1", false))).Code.Should().Be(ProductionErrorCodes.ReasonCategoryNotAllowed);
        (await Rule(() => svc.AssignReasonAsync(old.Id, Breakdown, null, "u1", false))).Code.Should().Be(ProductionErrorCodes.EventFinalized);
        (await svc.AssignReasonAsync(old.Id, Breakdown, null, "admin", canEditFinalized: true))!.LossReasonId.Should().Be(Breakdown);
    }

    [Fact]
    public async Task ManualEvent_RejectsOverlap_AndNonManualReason()
    {
        var (svc, ev, _) = Create();
        ev.Items.Add(new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Running, StartedAtUtc = Now.AddHours(-3), EndedAtUtc = Now.AddHours(-2), Source = EquipmentEventSource.Auto });

        (await Rule(() => svc.CreateManualAsync(new ManualStateRequest(Station, EquipmentState.Down, Now.AddHours(-2.5), Now.AddHours(-1.5), Breakdown, null), "u1")))
            .Code.Should().Be(ProductionErrorCodes.OverlapAutoEvent);
        (await Rule(() => svc.CreateManualAsync(new ManualStateRequest(Station, EquipmentState.Down, Now.AddHours(-1), Now, NoManual, null), "u1")))
            .Code.Should().Be(ProductionErrorCodes.ReasonNotManual);
        (await svc.CreateManualAsync(new ManualStateRequest(Station, EquipmentState.Down, Now.AddHours(-1), Now, Breakdown, null), "u1")).Source.Should().Be("Manual");
    }

    [Fact]
    public async Task Counts_ManualRejectGreaterThanTotal_422_AndHourAggregation()
    {
        var (svc, _, cn) = Create();
        (await Rule(() => svc.AddManualCountAsync(new ManualCountRequest(Station, Now, 5, 6, null)))).Code.Should().Be(ProductionErrorCodes.RejectGreaterThanTotal);

        await svc.HandleCountAsync("CNC01", Now.AddMinutes(1), 10, 1, Guid.NewGuid());
        await svc.HandleCountAsync("CNC01", Now.AddMinutes(2), 5, 9, Guid.NewGuid());   // reject chặn ≤ total
        await svc.AddManualCountAsync(new ManualCountRequest(Station, Now.AddMinutes(70).AddSeconds(15), 3, 0, null));

        cn.Items.Should().Contain(c => c.RejectQty == 5 && c.TotalQty == 5);
        cn.Items.Last().BucketStartUtc.Should().Be(Now.AddMinutes(70), "tròn phút");
        var hours = await svc.CountsAsync(Station, Now, Now.AddHours(2), "Hour");
        hours.Select(h => h.TotalQty).Should().Equal(15, 3);
    }

    [Fact]
    public async Task Query_RangeOver31Days_400()
        => (await Rule(() => Create().Svc.QueryAsync(Station, Now.AddDays(-40), Now, null, false))).Status.Should().Be(400);

    // ── Migration ──
    public static IEnumerable<object[]> Providers() => new[] { new object[] { "SqlServer" }, new object[] { "Npgsql" } };

    private static ProductionDbContext Ctx(string p) => p == "SqlServer"
        ? new SqlServerProductionDbContextFactory().CreateDbContext(Array.Empty<string>())
        : new NpgsqlProductionDbContextFactory().CreateDbContext(Array.Empty<string>());

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_SnapshotMatches_AndCreateR13Tables(string provider)
    {
        using var ctx = Ctx(provider);
        var snapshot = ctx.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel m) snapshot = m.FinalizeModel();
        snapshot = ctx.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        ctx.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), ctx.GetService<IDesignTimeModel>().Model.GetRelationalModel())
            .Should().BeEmpty();

        var sql = ctx.GetService<IMigrator>().GenerateScript();
        foreach (var t in new[] { "production_orders", "equipment_state_events", "production_counts", "processed_messages" })
            sql.Should().Contain(provider == "SqlServer" ? $"CREATE TABLE [{t}]" : $"CREATE TABLE {t} ");
        sql.Should().Contain("ux_equipment_state_events_open", "tối đa 1 event mở mỗi máy");
    }

    // ── Phân quyền ──
    [Fact]
    public void Endpoints_UsePermissionPolicies()
    {
        var actions = new[] { typeof(EquipmentStatesController), typeof(ProductionCountsController) }
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes().Any(a => a is Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute)).ToList();

        actions.Should().HaveCount(7); // PR11–PR17
        actions.Should().OnlyContain(m => m.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.Policy != null));
        typeof(EquipmentStatesController).GetMethod(nameof(EquipmentStatesController.Query))!.GetCustomAttribute<AuthorizeAttribute>()!.Policy
            .Should().Be(ProductionPermissions.EquipmentStateReadOrInternal);
    }
}
