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

namespace ProductionService.Tests.R32;

/// <summary>R32 — tham số OEE: kiểm hợp lệ, gộp máy → nhà máy → cấu hình, cache, dùng trong R13, migration, phân quyền.</summary>
public class R32OeeSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid(), Other = Guid.NewGuid();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed class Repo : IOeeSettingsRepository
    {
        public readonly List<OeeSettings> Rows = new();
        public int Reads;
        public Task<IReadOnlyList<OeeSettings>> GetAllAsync(CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<OeeSettings>>(Rows.ToList());
        }
        public Task UpsertAsync(OeeSettings s, CancellationToken ct = default)
        {
            Rows.RemoveAll(r => r.StationId == s.StationId);
            Rows.Add(s);
            return Task.CompletedTask;
        }
        public Task<bool> DeleteAsync(Guid stationId, CancellationToken ct = default) => Task.FromResult(Rows.RemoveAll(r => r.StationId == stationId) > 0);
    }

    private static (OeeSettingsService Svc, Repo Repo, Clock Clock) Create()
    {
        var repo = new Repo();
        var clock = new Clock();
        return (new OeeSettingsService(repo, new OeeSettingsCache(), new OeeRuntimeOptions { MinorStopThresholdSec = 90 }, clock), repo, clock);
    }

    private static UpdateOeeSettingsRequest Req(Guid? station, decimal? target = 0.85m, int minor = 120, int? downtime = 10, int? unassigned = 30, int finalize = 24)
        => new(station, target, minor, downtime, unassigned, finalize);

    [Theory]
    [InlineData(1.2, 120, 24, OeeSettingsErrorCodes.TargetOutOfRange)]
    [InlineData(-0.1, 120, 24, OeeSettingsErrorCodes.TargetOutOfRange)]
    [InlineData(0.85, -1, 24, OeeSettingsErrorCodes.InvalidThreshold)]
    [InlineData(0.85, 120, 0, OeeSettingsErrorCodes.InvalidThreshold)]
    public async Task Update_Validates(double target, int minor, int finalize, string code)
    {
        var (svc, _, _) = Create();
        var ex = await FluentActions.Awaiting(() => svc.UpdateAsync(Req(null, (decimal)target, minor, finalize: finalize), "u"))
            .Should().ThrowAsync<ProductionRuleException>();
        ex.Which.Code.Should().Be(code);
    }

    [Fact]
    public async Task Update_RejectsNonPositiveAlert()
        => (await FluentActions.Awaiting(() => Create().Svc.UpdateAsync(Req(null, downtime: 0), "u")).Should().ThrowAsync<ProductionRuleException>())
            .Which.Code.Should().Be(OeeSettingsErrorCodes.InvalidThreshold);

    [Fact]
    public async Task Resolve_StationOverride_ThenPlantDefault_ThenConfig()
    {
        var (svc, _, _) = Create();

        var none = await svc.GetEffectiveAsync(Station);
        none.MinorStopThresholdSec.Should().Be(90, "chưa có dòng nào → cấu hình Oee:*");
        none.FinalizeAfterHours.Should().Be(24);
        none.IsDefault.Should().BeTrue();

        await svc.UpdateAsync(Req(null, 0.8m, 100), "admin");
        var plant = await svc.GetEffectiveAsync(Station);
        (plant.OeeTarget, plant.MinorStopThresholdSec, plant.IsDefault).Should().Be((0.8m, 100, true));
        plant.UpdatedByUserId.Should().Be("admin");
        (await svc.GetEffectiveAsync(null)).IsDefault.Should().BeFalse("nhà máy đã có dòng mặc định");

        var own = await svc.UpdateAsync(Req(Station, 0.9m, 30), "eng");
        (own.OeeTarget, own.MinorStopThresholdSec, own.IsDefault).Should().Be((0.9m, 30, false));
        (await svc.GetEffectiveAsync(Other)).MinorStopThresholdSec.Should().Be(100, "máy khác vẫn theo nhà máy");

        (await svc.ResetAsync(Station)).Should().BeTrue();
        (await svc.GetEffectiveAsync(Station)).IsDefault.Should().BeTrue();
        (await svc.ResetAsync(Station)).Should().BeFalse();
    }

    [Fact]
    public async Task Cache_ReadsOncePerTtl_AndInvalidatesOnWrite()
    {
        var (svc, repo, clock) = Create();
        await svc.GetEffectiveAsync(Station);
        await svc.GetEffectiveAsync(Other);
        repo.Reads.Should().Be(1);

        clock.At = Now + OeeSettingsCache.Ttl;
        await svc.GetEffectiveAsync(Station);
        repo.Reads.Should().Be(2);

        await svc.UpdateAsync(Req(Station, minor: 45), "u");
        (await svc.GetEffectiveAsync(Station)).MinorStopThresholdSec.Should().Be(45, "PUT xóa cache ngay");
    }

    /// <summary>R13 dùng ngưỡng dừng ngắn của từng máy thay vì cấu hình chung.</summary>
    [Fact]
    public async Task EquipmentStateService_UsesStationThreshold()
    {
        var (settings, _, _) = Create();
        await settings.UpdateAsync(Req(Station, minor: 30), "u");   // 60 s > 30 s → không phải dừng ngắn

        var events = new List<EquipmentStateEvent>();
        var repo = new Mock<IEquipmentStateRepository>();
        repo.Setup(r => r.GetFromAsync(Station, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => events.ToList());
        repo.Setup(r => r.SaveAsync(It.IsAny<IEnumerable<EquipmentStateEvent>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<EquipmentStateEvent>, CancellationToken>((added, _) => events.AddRange(added.Where(a => !events.Contains(a))))
            .Returns(Task.CompletedTask);
        var stations = new Mock<IStationDirectory>();
        stations.Setup(s => s.ResolveByEdgeCodeAsync("M1", It.IsAny<CancellationToken>())).ReturnsAsync(Station);
        var svc = new EquipmentStateService(repo.Object, Mock.Of<IProductionCountRepository>(), stations.Object, Mock.Of<ILossReasonDirectory>(),
            Mock.Of<IRunningOrderResolver>(), settings, new Clock(), NullLogger<EquipmentStateService>.Instance);

        await svc.HandleStateChangedAsync("M1", "Down", Now.AddMinutes(-10), Guid.NewGuid());
        await svc.HandleStateChangedAsync("M1", "Running", Now.AddMinutes(-9), Guid.NewGuid());

        events.Single(e => e.State == EquipmentState.Down).LossReasonId.Should().Be(SystemLossReasons.Unassigned);
    }

    public static IEnumerable<object[]> Providers() => new[] { new object[] { "SqlServer" }, new object[] { "Npgsql" } };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_SnapshotMatches_AndCreateOeeSettings(string provider)
    {
        using ProductionDbContext ctx = provider == "SqlServer"
            ? new SqlServerProductionDbContextFactory().CreateDbContext(Array.Empty<string>())
            : new NpgsqlProductionDbContextFactory().CreateDbContext(Array.Empty<string>());
        var snapshot = ctx.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel m) snapshot = m.FinalizeModel();
        snapshot = ctx.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        ctx.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), ctx.GetService<IDesignTimeModel>().Model.GetRelationalModel())
            .Should().BeEmpty();

        var sql = ctx.GetService<IMigrator>().GenerateScript(fromMigration: ctx.Database.GetMigrations().Single(x => x.EndsWith("_AddWorkOrderExecution")));
        sql.Should().Contain(provider == "SqlServer" ? "CREATE TABLE [oee_settings]" : "CREATE TABLE oee_settings ");
        sql.Should().Contain("ux_oee_settings_station").And.Contain("ck_oee_settings_target");
    }

    [Fact]
    public void Endpoints_UsePermissionPolicies()
    {
        Policy(nameof(OeeSettingsController.Get)).Should().Be(ProductionPermissions.OeeRead);
        Policy(nameof(OeeSettingsController.Put)).Should().Be(ProductionPermissions.OeeConfig);
        Policy(nameof(OeeSettingsController.Reset)).Should().Be(ProductionPermissions.OeeConfig);

        static string? Policy(string method) => typeof(OeeSettingsController).GetMethod(method)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy;
    }
}
