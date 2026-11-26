using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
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

namespace ProductionService.Tests.R16;

/// <summary>R16 — OeeService (PR18, PR21, PR25 + job), hợp đồng JSON collector, phân quyền, migration.</summary>
public class R16OeeServiceTests
{
    private static readonly Guid Line = Guid.NewGuid(), M1 = Guid.NewGuid(), M2 = Guid.NewGuid(), Untracked = Guid.NewGuid(), Shift = Guid.NewGuid();
    private static readonly DateTimeOffset Day0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Day0.AddHours(12).AddMinutes(7);
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed class Master : IOeeMasterDirectory
    {
        public Task<IReadOnlyList<StationInfo>> GetStationsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StationInfo>>(new[]
        {
            new StationInfo(Line, "L1", "Line 1", null, EquipmentLevel.ProductionLine, false),
            new StationInfo(M1, "M1", "Máy 1", Line, EquipmentLevel.WorkCenter, true),
            new StationInfo(M2, "M2", "Máy 2", Line, EquipmentLevel.WorkCenter, true),
            new StationInfo(Untracked, "M3", "Máy 3", Line, EquipmentLevel.WorkCenter, false)
        });

        /// <summary>Mỗi ngày một ca 06:00–14:00.</summary>
        public Task<IReadOnlyList<ShiftWindow>> GetPlannedWindowsAsync(Guid stationId, DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            var list = new List<ShiftWindow>();
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                var start = new DateTimeOffset(d.ToDateTime(new TimeOnly(6, 0)), TimeSpan.Zero);
                list.Add(new ShiftWindow(Shift, "A", d, start, start.AddHours(8), Array.Empty<BreakWindow>()));
            }
            return Task.FromResult<IReadOnlyList<ShiftWindow>>(list);
        }

        public Task<decimal?> GetPriSecAsync(Guid stationId, Guid partId, DateOnly at, CancellationToken ct = default) => Task.FromResult<decimal?>(30m);
    }

    private sealed class Results : IOeeResultRepository
    {
        public readonly List<OeeResult> Rows = new();
        public Task<bool> UpsertAsync(OeeResult result, bool force = false, CancellationToken ct = default)
        {
            var i = Rows.FindIndex(r => r.StationId == result.StationId && r.ShiftDate == result.ShiftDate && r.ShiftConfigId == result.ShiftConfigId);
            if (i >= 0 && Rows[i].IsFinal && !force) return Task.FromResult(false);
            if (i >= 0) Rows[i] = result; else Rows.Add(result);
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<OeeResult>> QueryAsync(IReadOnlyCollection<Guid>? stationIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<OeeResult>>(Rows.Where(r => (stationIds == null || stationIds.Contains(r.StationId))
                                                                        && r.PeriodStartUtc >= from && r.PeriodStartUtc < to).ToList());
    }

    private static (OeeService Svc, Results Res, OeeRecalcQueue Queue, Clock Clock) Create()
    {
        var events = new Mock<IEquipmentStateRepository>();
        events.Setup(e => e.QueryAsync(It.IsAny<Guid?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), null, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid? s, DateTimeOffset f, DateTimeOffset t, EquipmentState? _, bool _, CancellationToken _) =>
                new[] { new EquipmentStateEvent { StationId = s!.Value, State = EquipmentState.Running, StartedAtUtc = Day0 } });
        var order = Guid.NewGuid();
        var counts = new Mock<IProductionCountRepository>();
        counts.Setup(c => c.QueryAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid s, DateTimeOffset f, DateTimeOffset t, CancellationToken _) =>
                new[] { new ProductionCount { StationId = s, BucketStartUtc = f, TotalQty = (decimal)(t - f).TotalMinutes, ProductionOrderId = order } });
        var exec = new Mock<IWorkOrderExecutionRepository>();
        exec.Setup(x => x.GetStationReportsAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ProductionReport>());
        exec.Setup(x => x.QueryAsync(It.IsAny<WorkOrderFilter>(), It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<ProductionOrder>());
        var orders = new Mock<IProductionOrderRepository>();
        orders.Setup(o => o.GetByIdAsync(order.ToString("D"), It.IsAny<CancellationToken>())).ReturnsAsync(new ProductionOrder { Id = order, PartId = Guid.NewGuid() });

        var res = new Results();
        var queue = new OeeRecalcQueue();
        var clock = new Clock();
        var svc = new OeeService(new Master(), res, events.Object, counts.Object, exec.Object, orders.Object, Mock.Of<ILossReasonDirectory>(),
            new StaticOeeSettingsProvider(new OeeRuntimeOptions()), queue, clock, NullLogger<OeeService>.Instance);
        return (svc, res, queue, clock);
    }

    private static async Task<ProductionRuleException> Rule(Func<Task> act) => (await act.Should().ThrowAsync<ProductionRuleException>()).Which;

    [Fact]
    public async Task Job_CalculatesOpenShifts_OfTrackedStationsOnly()
    {
        var (svc, res, _, _) = Create();
        (await svc.RecalculateOpenShiftsAsync()).Should().BeGreaterThan(0);
        res.Rows.Select(r => r.StationId).Distinct().Should().BeEquivalentTo(new[] { M1, M2 });
        // ca hôm nay đang chạy 06:00–12:07: POT = 6h07
        res.Rows.Single(r => r.StationId == M1 && r.ShiftDate == DateOnly.FromDateTime(Day0.UtcDateTime)).PotSec.Should().Be(6 * 3600 + 7 * 60);
        res.Rows.Should().NotContain(r => r.IsFinal, "ca đã chốt không tính lại");
    }

    [Fact]
    public async Task Summary_ByProductionLine_SumsElements()
    {
        var (svc, res, _, _) = Create();
        res.Rows.Add(Result(M1, pbt: 27000, apt: 25200));
        res.Rows.Add(Result(M2, pbt: 10000, apt: 5000));

        var line = (await svc.SummaryAsync(Day0, Day0.AddDays(1), "ProductionLine", null)).Single();
        line.SubjectId.Should().Be(Line);
        line.Level.Should().Be("ProductionLine");
        line.Availability.Should().BeApproximately(30200m / 37000m, 0.000001m);

        (await svc.SummaryAsync(Day0, Day0.AddDays(1), "Station", Line)).Should().HaveCount(2);
        (await Rule(() => svc.SummaryAsync(Day0, Day0.AddDays(400), "Station", null))).Status.Should().Be(400);
        (await Rule(() => svc.SummaryAsync(Day0, Day0.AddDays(1), "Plant", null))).Code.Should().Be(OeeErrorCodes.InvalidLevel);
    }

    private static OeeResult Result(Guid station, int pbt, int apt)
    {
        var r = new OeeResult { StationId = station, ShiftConfigId = Shift, ShiftCode = "A", ShiftDate = DateOnly.FromDateTime(Day0.UtcDateTime), PeriodStartUtc = Day0.AddHours(6),
            PeriodEndUtc = Day0.AddHours(14), PotSec = pbt, PbtSec = pbt, AptSec = apt, PriQtySec = apt, ProducedQty = 10, GoodQty = 10 };
        OeeCalculator.ApplyRatios(r);
        return r;
    }

    [Fact]
    public async Task Recalculate_QueuesShifts_AndRejectsOver93Days()
    {
        var (svc, _, queue, _) = Create();
        var resp = await svc.QueueRecalculateAsync(new OeeRecalculateRequest(M1, Day0, Day0.AddDays(3)));
        resp.ShiftsQueued.Should().Be(3);
        queue.Reader.TryRead(out var job).Should().BeTrue();
        job!.Force.Should().BeTrue("PR21 tính lại cả ca đã chốt");

        var ex = await Rule(() => svc.QueueRecalculateAsync(new OeeRecalculateRequest(null, Day0, Day0.AddDays(94))));
        (ex.Code, ex.Status).Should().Be((OeeErrorCodes.RangeTooLarge, 422));
    }

    // ── PR25 ──
    [Fact]
    public async Task Series_CollectorMode_AllMetricsOfTrackedStations_TsIsWindowStart()
    {
        var (svc, _, _, _) = Create();
        var resp = await svc.SeriesAsync(null, null, null, null, null, "10m");

        resp.Series.Select(p => p.SubjectId).Distinct().Should().BeEquivalentTo(new[] { M1, M2 });
        resp.Series.Should().OnlyContain(p => p.Ts == Day0.AddHours(11).AddMinutes(50) && p.SubjectKind == "station");
        resp.Series.Where(p => p.SubjectId == M1).Select(p => p.MetricCode).Should()
            .BeEquivalentTo(new[] { "oee", "availability", "effectiveness", "quality", "downtime_min", "produced_qty", "planned_qty", "reject_rate" });
        resp.Series.Single(p => p.SubjectId == M1 && p.MetricCode == "produced_qty").Value.Should().Be(10, "1 sp/phút × 10 phút");
        resp.Series.Single(p => p.SubjectId == M1 && p.MetricCode == "effectiveness").Value.Should().Be(0.5m, "10 × 30 s / 600 s");
    }

    [Fact]
    public async Task Series_Validation()
    {
        var (svc, _, _, _) = Create();
        (await Rule(() => svc.SeriesAsync(null, null, null, null, null, "7m"))).Code.Should().Be(OeeErrorCodes.InvalidWindow);
        (await Rule(() => svc.SeriesAsync("mtbf", Day0, Day0.AddDays(1), "Shift", null, null))).Status.Should().Be(400);
        (await Rule(() => svc.SeriesAsync("oee", Day0, Day0.AddDays(8), "Hour", null, null))).Code.Should().Be(OeeErrorCodes.RangeTooLarge);
    }

    [Fact]
    public async Task Series_ShiftAndHourBuckets()
    {
        var (svc, res, _, _) = Create();
        res.Rows.Add(Result(M1, 27000, 25200));
        (await svc.SeriesAsync("availability", Day0, Day0.AddDays(1), "Shift", M1, null)).Series.Single().Dims["shiftCode"].Should().Be("A");

        var hours = (await svc.SeriesAsync("produced_qty", Day0.AddHours(5), Day0.AddHours(8), "Hour", M1, null)).Series;
        hours.Select(p => p.Ts.Hour).Should().Equal(6, 7);   // 05:00 ngoài ca → không có điểm
        hours.Should().OnlyContain(p => p.Value == 60);
    }

    /// <summary>Hợp đồng với <c>collector._to_point</c>: khóa camelCase ts, metricCode, subjectKind, subjectId, value (số), sampleN, dims.</summary>
    [Fact]
    public async Task Series_Json_MatchesCollectorContract()
    {
        const string sample = """
            {"series":[{"ts":"2026-10-05T11:50:00+00:00","metricCode":"oee","subjectKind":"station","subjectId":"6f1c2c1e-0000-4000-8000-000000000001","value":0.72,"sampleN":1,"dims":{"shiftCode":"A"}}]}
            """;
        var expectedKeys = JsonDocument.Parse(sample).RootElement.GetProperty("series")[0].EnumerateObject().Select(p => p.Name).ToList();

        var (svc, _, _, _) = Create();
        var json = JsonSerializer.Serialize(await svc.SeriesAsync(null, null, null, null, null, "10m"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var points = JsonDocument.Parse(json).RootElement.GetProperty("series").EnumerateArray().ToList();

        points.Should().NotBeEmpty();
        foreach (var p in points)
        {
            p.EnumerateObject().Select(x => x.Name).Should().BeEquivalentTo(expectedKeys);
            p.GetProperty("value").ValueKind.Should().Be(JsonValueKind.Number);
            DateTimeOffset.Parse(p.GetProperty("ts").GetString()!).Should().Be(Day0.AddHours(11).AddMinutes(50));
            p.GetProperty("dims").ValueKind.Should().Be(JsonValueKind.Object);
        }
    }

    // ── Phân quyền ──
    [Fact]
    public void Endpoints_UsePolicies()
    {
        string? Policy(string m) => typeof(OeeController).GetMethod(m)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy;
        Policy(nameof(OeeController.Summary)).Should().Be(ProductionPermissions.OeeRead);
        Policy(nameof(OeeController.Trend)).Should().Be(ProductionPermissions.OeeRead);
        Policy(nameof(OeeController.Results)).Should().Be(ProductionPermissions.OeeReadOrInternal);
        Policy(nameof(OeeController.Recalculate)).Should().Be(ProductionPermissions.OeeConfig);
        Policy(nameof(OeeController.Series)).Should().Be(ProductionPermissions.OeeReadOrAggregateScope);
    }

    [Theory]
    [InlineData("readonly-aggregate", true)]
    [InlineData("ai-signal-write readonly-aggregate", true)]
    [InlineData("ai-signal-write", false)]
    public async Task ServiceToken_Scope_GrantsSeries(string scope, bool allowed)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("client_id", "qone-insight"), new Claim("scope", scope) }, "Bearer"));
        var requirement = new PermissionRequirement(ProductionPermissions.OeeRead, false, ProductionPermissions.ReadonlyAggregateScope);
        var context = new AuthorizationHandlerContext(new[] { requirement }, user, null);
        var handler = new PermissionHandler(Mock.Of<IPermissionLookup>(), Mock.Of<IHttpContextAccessor>());
        await handler.HandleAsync(context);
        context.HasSucceeded.Should().Be(allowed);
    }

    // ── Migration ──
    public static IEnumerable<object[]> Providers() => new[] { new object[] { "SqlServer" }, new object[] { "Npgsql" } };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_SnapshotMatches_AndCreateOeeResults(string provider)
    {
        using ProductionDbContext ctx = provider == "SqlServer"
            ? new SqlServerProductionDbContextFactory().CreateDbContext(Array.Empty<string>())
            : new NpgsqlProductionDbContextFactory().CreateDbContext(Array.Empty<string>());
        var snapshot = ctx.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel m) snapshot = m.FinalizeModel();
        snapshot = ctx.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        ctx.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), ctx.GetService<IDesignTimeModel>().Model.GetRelationalModel())
            .Should().BeEmpty();

        var sql = ctx.GetService<IMigrator>().GenerateScript(fromMigration: ctx.Database.GetMigrations().Single(x => x.EndsWith("_AddOeeSettings")));
        sql.Should().Contain(provider == "SqlServer" ? "CREATE TABLE [oee_results]" : "CREATE TABLE oee_results ");
        sql.Should().Contain("ux_oee_results_station_shift");
    }
}
