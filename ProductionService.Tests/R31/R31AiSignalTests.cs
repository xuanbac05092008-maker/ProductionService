using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Persistence;
using Xunit;

namespace ProductionService.Tests.R31;

/// <summary>R31 — PR32–PR36: nhận tín hiệu AI idempotent, phản hồi, chuyển thành lệnh bảo trì, phân quyền scope.</summary>
public class R31AiSignalTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed class Repo : IAiSignalRepository
    {
        public readonly List<AiSignal> Items = new();
        public Task<AiSignal?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Items.FirstOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<AiSignal>> QueryAsync(Guid? stationId, string? detectorCode, AiSignalState? state, DateTimeOffset? from,
            DateTimeOffset? to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiSignal>>(Items
                .Where(s => (stationId == null || s.StationId == stationId) && (detectorCode == null || s.DetectorCode == detectorCode)
                            && (state == null || s.State == state)).ToList());
        public Task AddAsync(AiSignal signal, CancellationToken ct = default)
        {
            Items.Add(signal);
            return Task.CompletedTask;
        }
        public Task SaveAsync(AiSignal signal, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<AiSignalFeedback>> GetFeedbackAsync(DateTimeOffset? since, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiSignalFeedback>>(Items.SelectMany(s => s.Feedback)
                .Where(f => since is { } t ? f.CreatedAtUtc >= t : f.SyncedAtUtc == null).ToList());
        public Task MarkFeedbackSyncedAsync(IReadOnlyCollection<Guid> ids, DateTimeOffset syncedAtUtc, CancellationToken ct = default)
        {
            foreach (var f in Items.SelectMany(s => s.Feedback).Where(f => ids.Contains(f.Id))) f.SyncedAtUtc = syncedAtUtc;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGage : IMaintenanceOrderClient
    {
        public bool Down;
        public int Calls;
        public Task<MaintenanceOrderCreated> CreateFromAiSignalAsync(Guid stationId, Guid aiSignalId, int priority, string? findings, CancellationToken ct = default)
        {
            Calls++;
            if (Down) throw new ProductionRuleException(AiSignalErrorCodes.MaintenanceUnavailable, "ProductionService không sẵn sàng.", 503);
            return Task.FromResult(new MaintenanceOrderCreated(Guid.NewGuid(), "MO-20261005-0001"));
        }
    }

    private sealed class NoopPublisher : IAlertPublisher
    {
        public Task PublishAsync<T>(T message, CancellationToken ct = default) where T : class => Task.CompletedTask;
    }

    private static (AiSignalService Svc, Repo Repo, FakeGage Gage, Clock Clock) Create()
    {
        var repo = new Repo();
        var gage = new FakeGage();
        var clock = new Clock();
        return (new AiSignalService(repo, gage, new NoopPublisher(), clock), repo, gage, clock);
    }

    private static AiSignalRequest Request(Guid? id = null, string detector = "PERF_DECLINE", string? explanation = null, decimal confidence = 0.72m,
        Guid? station = null)
        => new(id ?? Guid.NewGuid(), detector, station ?? Station, "station", (station ?? Station).ToString("D"), "CNC-03", Now,
            Now.AddDays(-9), Now, explanation ?? "OEE ca 1 giảm đều 81% → 68% trong 9 ca; EWMA vượt ngưỡng từ ca 7",
            new { points = new[] { new { ts = Now, value = 0.81 } } }, confidence, "Kiểm tra trục chính", 36m, "hours");

    private static async Task<ProductionRuleException> Rule(Func<Task> act) => (await act.Should().ThrowAsync<ProductionRuleException>()).Which;

    [Fact]
    public async Task PR32_SameId_CreatesOnce()
    {
        var (svc, repo, _, _) = Create();
        var id = Guid.NewGuid();
        var first = await svc.ReceiveAsync(Request(id));
        var again = await svc.ReceiveAsync(Request(id));

        first.Created.Should().BeTrue();
        again.Created.Should().BeFalse();
        repo.Items.Should().ContainSingle();
        first.Dto.State.Should().Be("Open");
        JsonDocument.Parse(first.Dto.EvidenceJson).RootElement.GetProperty("points").GetArrayLength().Should().Be(1);
    }

    [Theory]
    [InlineData("ngắn quá", 0.5, AiSignalErrorCodes.ExplanationTooShort)]
    [InlineData(null, 1.5, AiSignalErrorCodes.ConfidenceOutOfRange)]
    [InlineData(null, -0.1, AiSignalErrorCodes.ConfidenceOutOfRange)]
    public async Task PR32_Validation(string? explanation, double confidence, string code)
        => (await Rule(() => Create().Svc.ReceiveAsync(Request(explanation: explanation, confidence: (decimal)confidence)))).Code.Should().Be(code);

    [Fact]
    public async Task PR32_UnknownDetector_Is422()
        => (await Rule(() => Create().Svc.ReceiveAsync(Request(detector: "MAGIC")))).Code.Should().Be(AiSignalErrorCodes.UnknownDetector);

    [Fact]
    public async Task PR33_PR34_FeedbackPerUser_IsUpsertedAndShownAsMyVerdict()
    {
        var (svc, repo, _, clock) = Create();
        var id = Guid.NewGuid();
        await svc.ReceiveAsync(Request(id));

        (await svc.FeedbackAsync(id, new AiFeedbackRequest("correct", "đúng thật"), "u1")).Should().BeTrue();
        repo.Items[0].State.Should().Be(AiSignalState.Acknowledged, "có phản hồi thì tín hiệu không còn Open");

        clock.At = Now.AddHours(1);
        await svc.FeedbackAsync(id, new AiFeedbackRequest("alreadyKnown", null), "u1");
        await svc.FeedbackAsync(id, new AiFeedbackRequest("incorrect", null), "u2");
        repo.Items[0].Feedback.Should().HaveCount(2, "mỗi người một phản hồi");

        var mine = (await svc.QueryAsync(null, null, null, null, null, "u1")).Single();
        mine.MyVerdict.Should().Be("alreadyKnown");
        mine.FeedbackCount.Should().Be(2);
        (await svc.QueryAsync(null, null, null, null, null, "u3")).Single().MyVerdict.Should().BeNull();

        (await Rule(() => svc.FeedbackAsync(id, new AiFeedbackRequest("maybe", null), "u1"))).Status.Should().Be(400);
        (await svc.FeedbackAsync(Guid.NewGuid(), new AiFeedbackRequest("correct", null), "u1")).Should().BeFalse();
    }

    [Fact]
    public async Task PR35_ConvertsOnce_AndReports503WhenGageDown()
    {
        var (svc, repo, gage, _) = Create();
        var id = Guid.NewGuid();
        await svc.ReceiveAsync(Request(id, detector: "RUL"));

        var order = await svc.ConvertToMaintenanceAsync(id, new ConvertToMaintenanceRequest(2, null));
        order!.OrderNo.Should().Be("MO-20261005-0001");
        repo.Items[0].State.Should().Be(AiSignalState.Converted);
        repo.Items[0].MaintenanceOrderId.Should().Be(order.MaintenanceOrderId);

        (await Rule(() => svc.ConvertToMaintenanceAsync(id, new ConvertToMaintenanceRequest(2, null)))).Code.Should().Be(AiSignalErrorCodes.AlreadyConverted);
        gage.Calls.Should().Be(1);

        var other = Guid.NewGuid();
        await svc.ReceiveAsync(Request(other));
        gage.Down = true;
        var ex = await Rule(() => svc.ConvertToMaintenanceAsync(other, new ConvertToMaintenanceRequest(1, null)));
        (ex.Code, ex.Status).Should().Be((AiSignalErrorCodes.MaintenanceUnavailable, 503));
        repo.Items.Single(s => s.Id == other).State.Should().Be(AiSignalState.Open, "ProductionService lỗi thì tín hiệu giữ nguyên trạng thái");
    }

    [Fact]
    public async Task PR36_PullsUnsyncedFeedback_AndMarksSynced()
    {
        var (svc, repo, _, clock) = Create();
        var id = Guid.NewGuid();
        await svc.ReceiveAsync(Request(id));
        await svc.FeedbackAsync(id, new AiFeedbackRequest("correct", "ok"), "u1");

        var first = await svc.PullFeedbackAsync(null);
        first.Should().ContainSingle().Which.Verdict.Should().Be("correct");
        repo.Items[0].Feedback[0].SyncedAtUtc.Should().Be(Now);

        (await svc.PullFeedbackAsync(null)).Should().BeEmpty("đã đồng bộ");
        clock.At = Now.AddHours(2);
        await svc.FeedbackAsync(id, new AiFeedbackRequest("incorrect", null), "u2");
        (await svc.PullFeedbackAsync(null)).Should().ContainSingle().Which.UserId.Should().Be("u2");
    }

    // ── Phân quyền ──
    [Fact]
    public void Endpoints_UsePolicies()
    {
        string? Policy(string m) => typeof(AiSignalsController).GetMethod(m)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy;
        Policy(nameof(AiSignalsController.Receive)).Should().Be(ProductionPermissions.AiSignalWriteScope);
        Policy(nameof(AiSignalsController.Query)).Should().Be(ProductionPermissions.AiSignalsRead);
        Policy(nameof(AiSignalsController.Feedback)).Should().Be(ProductionPermissions.AiSignalsFeedback);
        Policy(nameof(AiSignalsController.Convert)).Should().Be(ProductionPermissions.MaintenanceManage);
        Policy(nameof(AiSignalsController.PullFeedback)).Should().Be(ProductionPermissions.AiSignalsReadOrAggregateScope);
    }

    /// <summary>PR32 bằng token người dùng (có permission, không có scope) phải bị từ chối.</summary>
    [Theory]
    [InlineData("ai-signal-write", true)]
    [InlineData("readonly-aggregate", false)]
    [InlineData(null, false)]
    public async Task PR32_RequiresServiceTokenScope(string? scope, bool allowed)
    {
        var claims = new List<Claim> { new("permission", ProductionPermissions.AiSignalsRead) };
        if (scope is not null) claims.Add(new Claim("scope", scope));
        var context = new AuthorizationHandlerContext(new[] { new ScopeRequirement("ai-signal-write") },
            new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")), null);

        await new ScopeHandler().HandleAsync(context);
        context.HasSucceeded.Should().Be(allowed);
    }

    // ── Migration ──
    public static IEnumerable<object[]> Providers() => new[] { new object[] { "SqlServer" }, new object[] { "Npgsql" } };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_SnapshotMatches_AndCreateAiSignalTables(string provider)
    {
        using ProductionDbContext ctx = provider == "SqlServer"
            ? new SqlServerProductionDbContextFactory().CreateDbContext(Array.Empty<string>())
            : new NpgsqlProductionDbContextFactory().CreateDbContext(Array.Empty<string>());
        var snapshot = ctx.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel m) snapshot = m.FinalizeModel();
        snapshot = ctx.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        ctx.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), ctx.GetService<IDesignTimeModel>().Model.GetRelationalModel())
            .Should().BeEmpty();

        var sql = ctx.GetService<IMigrator>().GenerateScript(fromMigration: ctx.Database.GetMigrations().Single(x => x.EndsWith("_AddOeeResults")));
        foreach (var table in new[] { "ai_signals", "ai_signal_feedback" })
            sql.Should().Contain(provider == "SqlServer" ? $"CREATE TABLE [{table}]" : $"CREATE TABLE {table} ");
        sql.Should().Contain("ux_ai_signal_feedback_user").And.Contain("ck_ai_signals_confidence");
    }
}
