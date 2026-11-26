using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Application.DTOs.Maintenance;
using ProductionService.Application.Services.Maintenance;
using ProductionService.Domain.Entities;

using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Persistence;
using ProductionService.Infrastructure.Services;
using Xunit;

namespace ProductionService.Tests;

/// <summary>R20a–c — tài sản máy, kế hoạch/lệnh bảo trì, lịch chung, MTBF/MTTR, migration và phân quyền.</summary>
public class R20MaintenanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid(), Station2 = Guid.NewGuid();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    /// <summary>Kho trong bộ nhớ: entity là tham chiếu nên sửa tại chỗ giống EF tracking.</summary>
    private sealed class Store : IMaintenanceStore
    {
        public readonly List<EquipmentAsset> Assets = new();
        public readonly List<EquipmentAssetHistory> History = new();
        public readonly List<MaintenancePlan> Plans = new();
        public readonly List<MaintenanceOrder> Orders = new();
        public readonly List<CalibrationDueRow> Calibrations = new();
        public int Saves;

        public Task<EquipmentAsset?> GetAssetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Assets.FirstOrDefault(a => a.Id == id));
        public Task<EquipmentAsset?> GetAssetByCodeAsync(string code, CancellationToken ct = default) => Task.FromResult(Assets.FirstOrDefault(a => a.AssetCode == code));
        public Task<EquipmentAsset?> GetActiveAssetOnStationAsync(Guid stationId, CancellationToken ct = default)
            => Task.FromResult(Assets.FirstOrDefault(a => a.StationId == stationId && a.IsActive));
        public Task<(IReadOnlyList<EquipmentAsset> Items, int Total)> QueryAssetsAsync(AssetQuery query, CancellationToken ct = default)
            => Task.FromResult<(IReadOnlyList<EquipmentAsset>, int)>((Assets.ToList(), Assets.Count));
        public Task<IReadOnlyList<EquipmentAsset>> GetAssetsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EquipmentAsset>>(Assets.Where(a => ids.Contains(a.Id)).ToList());
        public void AddAsset(EquipmentAsset asset) => Assets.Add(asset);
        public void RemoveAsset(EquipmentAsset asset) => Assets.Remove(asset);
        public void AddHistory(EquipmentAssetHistory history) => History.Add(history);
        public Task<IReadOnlyList<EquipmentAssetHistory>> GetHistoryAsync(Guid assetId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EquipmentAssetHistory>>(History.Where(h => h.AssetId == assetId).ToList());
        public Task<bool> HasOpenOrdersAsync(Guid assetId, CancellationToken ct = default)
            => Task.FromResult(Orders.Any(o => o.AssetId == assetId && o.Status is MaintenanceOrderStatus.Open or MaintenanceOrderStatus.InProgress));

        public Task<MaintenancePlan?> GetPlanAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Plans.FirstOrDefault(p => p.Id == id));
        public Task<MaintenancePlan?> GetPlanByCodeAsync(string code, CancellationToken ct = default) => Task.FromResult(Plans.FirstOrDefault(p => p.Code == code));
        public Task<IReadOnlyList<MaintenancePlan>> QueryPlansAsync(Guid? assetId, bool activeOnly, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MaintenancePlan>>(Plans.Where(p => (assetId == null || p.AssetId == assetId) && (!activeOnly || p.IsActive)).ToList());
        public void AddPlan(MaintenancePlan plan) => Plans.Add(plan);
        public void RemovePlan(MaintenancePlan plan) => Plans.Remove(plan);

        public Task<MaintenanceOrder?> GetOrderAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Orders.FirstOrDefault(o => o.Id == id));
        public Task<IReadOnlyList<MaintenanceOrder>> QueryOrdersAsync(OrderQuery q, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MaintenanceOrder>>(Orders
                .Where(o => (q.AssetId == null || o.AssetId == q.AssetId) && (q.Status == null || o.Status == q.Status)
                            && (q.Type == null || o.Type == q.Type) && (q.From == null || o.RequestedAtUtc >= q.From)
                            && (q.To == null || o.RequestedAtUtc < q.To)).ToList());
        public Task<int> CountOrdersCreatedOnAsync(DateTimeOffset day, CancellationToken ct = default)
            => Task.FromResult(Orders.Count(o => o.RequestedAtUtc.UtcDateTime.Date == day.UtcDateTime.Date));
        public void AddOrder(MaintenanceOrder order) => Orders.Add(order);

        public Task<IReadOnlyList<CalibrationDueRow>> GetCalibrationDueAsync(int year, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CalibrationDueRow>>(Calibrations.Where(c => c.DueDateUtc.Year == year).ToList());

        public Task SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProduction : IProductionServiceClient
    {
        public bool IsConfigured { get; set; } = true;
        public bool Down;
        public double AptSec;
        public List<BreakdownEvent> Breakdowns = new();

        public Task<IReadOnlyList<OeeResultRow>> GetOeeResultsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
            => Down ? throw Unavailable() : Task.FromResult<IReadOnlyList<OeeResultRow>>(new[] { new OeeResultRow(stationId, from, to, (long)AptSec) });
        public Task<IReadOnlyList<BreakdownEvent>> GetBreakdownsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
            => Down ? throw Unavailable() : Task.FromResult<IReadOnlyList<BreakdownEvent>>(Breakdowns);

        private static MaintenanceRuleException Unavailable()
            => new(MaintenanceErrorCodes.ProductionUnavailable, "ProductionService không sẵn sàng.", 503);
    }

    private static (EquipmentAssetService Assets, MaintenanceService Maintenance, Store Db, Clock Clock, FakeProduction Production) Create()
    {
        var db = new Store();
        var clock = new Clock();
        var production = new FakeProduction();
        var excel = new MaintenanceExcel();
        return (new EquipmentAssetService(db, excel, clock), new MaintenanceService(db, production, excel, clock), db, clock, production);
    }

    private static UpsertAssetRequest AssetRequest(string code, Guid? station = null, string name = "Máy ép nhựa")
        => new(code, name, station, null, "Sodick", "TR05EH", "S012", null, null, null, null, null, null, null, null);

    private static async Task<MaintenanceRuleException> Rule(Func<Task> act) => await Assert.ThrowsAsync<MaintenanceRuleException>(act);

    // ── R20a ──
    [Fact]
    public async Task Asset_Create_WritesHistory_AndRejectsDuplicateCode()
    {
        var (assets, _, db, _, _) = Create();
        var dto = await assets.CreateAsync(AssetRequest("MEN103", Station), "u1", "Tuấn");
        Assert.Equal("MEN103", dto.AssetCode);
        Assert.Equal("InService", dto.Status);
        Assert.Single(db.History);

        var ex = await Rule(() => assets.CreateAsync(AssetRequest("MEN103"), "u1", "Tuấn"));
        Assert.Equal(MaintenanceErrorCodes.AssetCodeTaken, ex.Code);
        Assert.Equal(409, ex.Status);
    }

    [Fact]
    public async Task Asset_SecondActiveAssetOnSameStation_Is422()
    {
        var (assets, _, _, _, _) = Create();
        await assets.CreateAsync(AssetRequest("MEN001", Station), null, null);
        var ex = await Rule(() => assets.CreateAsync(AssetRequest("MEN002", Station), null, null));
        Assert.Equal(MaintenanceErrorCodes.StationAlreadyHasActiveAsset, ex.Code);
        Assert.Equal(422, ex.Status);

        // Vị trí khác thì được
        Assert.NotNull(await assets.CreateAsync(AssetRequest("MEN003", Station2), null, null));
    }

    [Fact]
    public async Task Asset_Delete_BlockedByOpenOrders()
    {
        var (assets, maintenance, db, _, _) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN010", Station), null, null);
        await maintenance.CreateOrderAsync(new CreateOrderRequest(asset.Id, null, null, "Corrective", 2, null, "kêu to", null), "u1");

        var ex = await Rule(() => assets.DeleteAsync(asset.Id));
        Assert.Equal(MaintenanceErrorCodes.AssetHasOpenOrders, ex.Code);

        db.Orders[0].Status = MaintenanceOrderStatus.Cancelled;
        Assert.True(await assets.DeleteAsync(asset.Id));
    }

    [Fact]
    public async Task Asset_Import_MapsSheetColumns_AndReportsRowErrors()
    {
        var (assets, _, db, _, _) = Create();
        using var file = BuildSheet();
        var result = await assets.ImportAsync(file, MaintenanceExcel.DefaultSheet, "u1", "Tuấn");

        Assert.Equal(2, result.Created);
        Assert.Equal(0, result.Updated);
        Assert.Single(result.Errors);
        Assert.Contains("Mã", result.Errors[0].Message, StringComparison.OrdinalIgnoreCase);

        var imported = db.Assets.Single(a => a.AssetCode == "MEN103");
        Assert.Equal("Sodick", imported.Manufacturer);
        Assert.Equal("TR05EH", imported.Model);
        var attributes = EquipmentAssetService.Parse(imported.AttributesJson);
        Assert.Equal("5", attributes["tonnage"]);
        Assert.Equal("Thành hình", attributes["department"]);
        Assert.Equal(new DateTimeOffset(2011, 12, 22, 0, 0, 0, TimeSpan.Zero), imported.ReceivedDateUtc);

        // Nhập lại cùng file: cập nhật, không nhân đôi
        file.Position = 0;
        var again = await assets.ImportAsync(file, MaintenanceExcel.DefaultSheet, "u1", "Tuấn");
        Assert.Equal(0, again.Created);
        Assert.Equal(2, again.Updated);
        Assert.Equal(2, db.Assets.Count);
    }

    private static MemoryStream BuildSheet()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(MaintenanceExcel.DefaultSheet);
        sheet.Cell(1, 2).Value = "DANH SÁCH MÁY MÓC THIẾT BỊ";
        var headers = new[] { "No.", "Ngày/tháng/Năm", "Tên thiết bị", "Số tấn", "Hãng sản xuất", "Chủng loại", "Serial No.", "Mã số quản lý", "Bộ phận quản lý" };
        for (var i = 0; i < headers.Length; i++) sheet.Cell(4, i + 2).Value = headers[i];

        void Row(int r, int no, DateTime? date, string name, object tonnage, string maker, string model, string serial, string code, string dept)
        {
            sheet.Cell(r, 2).Value = no;
            if (date is { } d) sheet.Cell(r, 3).Value = d;
            sheet.Cell(r, 4).Value = name;
            sheet.Cell(r, 5).Value = XLCellValue.FromObject(tonnage);
            sheet.Cell(r, 6).Value = maker;
            sheet.Cell(r, 7).Value = model;
            sheet.Cell(r, 8).Value = serial;
            sheet.Cell(r, 9).Value = code;
            sheet.Cell(r, 10).Value = dept;
        }

        Row(6, 1, new DateTime(2011, 12, 22), "Máy ép nhựa", 5, "Sodick", "TR05EH", "S012", "MEN103", "Thành hình");
        Row(7, 2, new DateTime(2009, 3, 3), "Máy ép nhựa", 5, "Sodick", "TR05EH", "S123", "MEN004", "Thành hình");
        Row(8, 3, new DateTime(2020, 1, 1), "Máy sấy", 2, "Matsui", "MJ2", "S999", "", "Thành hình");   // thiếu mã → lỗi dòng

        var ms = new MemoryStream();
        workbook.SaveAs(ms);
        ms.Position = 0;
        return ms;
    }

    // ── R20b ──
    [Fact]
    public async Task Plan_Calendar30Days_Lead7_IsDueOnDay23_OverdueAfter30()
    {
        var (assets, maintenance, db, clock, _) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN020", Station), null, null);
        var plan = await maintenance.CreatePlanAsync(new UpsertPlanRequest(asset.Id, "PM-30", "Bảo dưỡng 30 ngày", "Calendar", 30, null, 7, null, Now));
        Assert.Equal(Now.AddDays(30), plan.NextDueAtUtc);

        var entity = db.Plans.Single();
        clock.At = Now.AddDays(22);
        Assert.Equal(MaintenanceDueState.None, MaintenanceRules.DueState(entity, clock.At));
        clock.At = Now.AddDays(23);
        Assert.Equal(MaintenanceDueState.Due, MaintenanceRules.DueState(entity, clock.At));
        Assert.Single(await maintenance.ScanDueAsync());
        clock.At = Now.AddDays(31);
        Assert.Equal(MaintenanceDueState.Overdue, MaintenanceRules.DueState(entity, clock.At));
    }

    [Fact]
    public async Task Plan_RunHours_UsesProductionApt_AndSkipsWhenProductionDown()
    {
        var (assets, maintenance, _, _, production) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN021", Station), null, null);
        await maintenance.CreatePlanAsync(new UpsertPlanRequest(asset.Id, "PM-200H", "Bảo dưỡng 200 giờ", "RunHours", null, 200, 0, null, Now.AddDays(-30)));

        production.AptSec = 199 * 3600;
        Assert.Empty(await maintenance.ScanDueAsync());

        production.AptSec = 200 * 3600;
        var due = await maintenance.ScanDueAsync();
        Assert.Single(due);
        Assert.Equal(MaintenanceDueState.Due, due[0].State);

        production.Down = true;
        Assert.Empty(await maintenance.ScanDueAsync());   // quy tắc 3: bỏ qua, không ném lỗi
    }

    [Fact]
    public async Task Plan_MissingInterval_Is422()
    {
        var (assets, maintenance, _, _, _) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN022", Station), null, null);
        var ex = await Rule(() => maintenance.CreatePlanAsync(new UpsertPlanRequest(asset.Id, "PM-X", "Thiếu chu kỳ", "Calendar", null, null, 0, null, null)));
        Assert.Equal(MaintenanceErrorCodes.IntervalRequired, ex.Code);
    }

    [Fact]
    public async Task Order_Lifecycle_UpdatesAssetStatus_AndPlanNextDue()
    {
        var (assets, maintenance, db, clock, _) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN030", Station), null, null);
        var plan = await maintenance.CreatePlanAsync(new UpsertPlanRequest(asset.Id, "PM-Q", "Quý", "Calendar", 90, null, 7, null, Now));

        var order = await maintenance.CreateOrderAsync(new CreateOrderRequest(null, Station, plan.Id, "Corrective", 1, Guid.NewGuid(), "Kêu to", "kt1"), "u1");
        Assert.StartsWith("MO-20261005-", order.OrderNo);
        Assert.Equal(Station, order.StationIdSnapshot);
        Assert.Equal(plan.NextDueAtUtc, order.DueAtUtc);

        await maintenance.StartOrderAsync(order.Id);
        Assert.Equal(AssetStatus.UnderRepair, db.Assets[0].Status);

        var missing = await Rule(() => maintenance.CompleteOrderAsync(order.Id, new CompleteOrderRequest(" ", null)));
        Assert.Equal(MaintenanceErrorCodes.ActionRequired, missing.Code);

        clock.At = Now.AddHours(3);
        var done = await maintenance.CompleteOrderAsync(order.Id, new CompleteOrderRequest("Thay bạc đạn", null));
        Assert.Equal("Done", done!.Status);
        Assert.Equal(AssetStatus.InService, db.Assets[0].Status);
        Assert.Equal(clock.At, db.Plans[0].LastDoneAtUtc);
        Assert.Equal(clock.At.AddDays(90), db.Plans[0].NextDueAtUtc);

        var invalid = await Rule(() => maintenance.StartOrderAsync(order.Id));
        Assert.Equal(MaintenanceErrorCodes.InvalidTransition, invalid.Code);
    }

    [Fact]
    public async Task Order_OnStationWithoutAsset_Is422_AndInternalOrderIsIdempotent()
    {
        var (assets, maintenance, db, _, _) = Create();
        var ex = await Rule(() => maintenance.CreateOrderAsync(new CreateOrderRequest(null, Station2, null, "Corrective", 3, null, null, null), "u1"));
        Assert.Equal(MaintenanceErrorCodes.NoAssetOnStation, ex.Code);

        await assets.CreateAsync(AssetRequest("MEN040", Station), null, null);
        var signal = Guid.NewGuid();
        var first = await maintenance.CreateInternalOrderAsync(new InternalOrderRequest(Station, "Predictive", 2, signal, "Rung bất thường"));
        var again = await maintenance.CreateInternalOrderAsync(new InternalOrderRequest(Station, "Predictive", 2, signal, "Rung bất thường"));
        Assert.Equal(first.Id, again.Id);
        Assert.Single(db.Orders);
        Assert.Equal("Predictive", first.Type);
    }

    [Fact]
    public async Task Calendar_MergesMaintenanceAndCalibration()
    {
        var (assets, maintenance, db, _, _) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN050", Station), null, null);
        await maintenance.CreatePlanAsync(new UpsertPlanRequest(asset.Id, "PM-M", "Tháng", "Calendar", 30, null, 5, null, Now));
        db.Calibrations.Add(new CalibrationDueRow(Guid.NewGuid(), "CALIP-01", Now.AddDays(45), "Ok"));

        var entries = await maintenance.CalendarAsync(2026, null, includeCalibrations: true);
        Assert.Contains(entries, e => e.Kind == "Maintenance" && e.AssetOrGageCode == "MEN050");
        Assert.Contains(entries, e => e.Kind == "Calibration" && e.AssetOrGageCode == "CALIP-01");
        Assert.True(entries.SequenceEqual(entries.OrderBy(e => e.Date)));

        Assert.DoesNotContain(await maintenance.CalendarAsync(2026, null, includeCalibrations: false), e => e.Kind == "Calibration");
    }

    [Fact]
    public async Task Report_CountsOnTimeLateAndRepairHours()
    {
        var (assets, maintenance, db, clock, _) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN060", Station), null, null);
        db.Orders.AddRange(new[]
        {
            new MaintenanceOrder { Id = Guid.NewGuid(), OrderNo = "MO-1", AssetId = asset.Id, Type = MaintenanceOrderType.Preventive,
                Status = MaintenanceOrderStatus.Done, RequestedAtUtc = Now, DueAtUtc = Now.AddDays(2), CompletedAtUtc = Now.AddDays(1) },
            new MaintenanceOrder { Id = Guid.NewGuid(), OrderNo = "MO-2", AssetId = asset.Id, Type = MaintenanceOrderType.Preventive,
                Status = MaintenanceOrderStatus.Done, RequestedAtUtc = Now, DueAtUtc = Now.AddDays(2), CompletedAtUtc = Now.AddDays(3) },
            new MaintenanceOrder { Id = Guid.NewGuid(), OrderNo = "MO-3", AssetId = asset.Id, Type = MaintenanceOrderType.Corrective,
                Status = MaintenanceOrderStatus.Done, RequestedAtUtc = Now, StartedAtUtc = Now, CompletedAtUtc = Now.AddHours(2.5) }
        });

        var (headers, rows) = await maintenance.ReportAsync(Now.AddDays(-1), Now.AddDays(10), "Asset");
        var row = Assert.Single(rows);
        Assert.Equal("MEN060", row[0]);
        Assert.Equal(2, row[headers.ToList().IndexOf("plannedOrders")]);
        Assert.Equal(1, row[headers.ToList().IndexOf("onTime")]);
        Assert.Equal(1, row[headers.ToList().IndexOf("late")]);
        Assert.Equal(1, row[headers.ToList().IndexOf("correctiveOrders")]);
        Assert.Equal(2.5, row[headers.ToList().IndexOf("repairHours")]);

        var bytes = await maintenance.ReportXlsxAsync(Now.AddDays(-1), Now.AddDays(10), "Asset");
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal("group", workbook.Worksheet(1).Cell(1, 1).GetString());
    }

    // ── R20c ──
    [Fact]
    public async Task Reliability_MatchesHandCalculation()
    {
        var (assets, maintenance, db, _, production) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN070", Station), null, null);
        var event1 = Guid.NewGuid();
        production.AptSec = 300 * 3600;            // 300 giờ chạy
        production.Breakdowns = new List<BreakdownEvent>
        {
            new(event1, Now, Now.AddHours(2), 7200),
            new(Guid.NewGuid(), Now.AddDays(1), Now.AddDays(1).AddHours(1), 3600)
        };
        db.Orders.AddRange(new[]
        {
            new MaintenanceOrder { Id = Guid.NewGuid(), OrderNo = "MO-A", AssetId = asset.Id, Type = MaintenanceOrderType.Corrective,
                Status = MaintenanceOrderStatus.Done, RequestedAtUtc = Now, StateEventId = event1, CompletedAtUtc = Now.AddHours(3) },
            new MaintenanceOrder { Id = Guid.NewGuid(), OrderNo = "MO-B", AssetId = asset.Id, Type = MaintenanceOrderType.Corrective,
                Status = MaintenanceOrderStatus.Done, RequestedAtUtc = Now.AddDays(1), StartedAtUtc = Now.AddDays(1), CompletedAtUtc = Now.AddDays(1).AddHours(1) }
        });

        var result = await maintenance.ReliabilityAsync(asset.Id, null, Now.AddDays(-1), Now.AddDays(2));
        Assert.NotNull(result);
        Assert.Equal(2, result!.Failures);
        Assert.Equal(150d, result.MtbfHours);          // 300 giờ / 2 lần hỏng
        Assert.Equal(2d, result.MttrHours);            // (3 giờ + 1 giờ) / 2
        Assert.Equal(10800, result.BreakdownDowntimeSec);
    }

    [Fact]
    public async Task Reliability_ProductionDown_Is503()
    {
        var (assets, maintenance, _, _, production) = Create();
        var asset = await assets.CreateAsync(AssetRequest("MEN080", Station), null, null);
        production.Down = true;

        var ex = await Rule(() => maintenance.ReliabilityAsync(asset.Id, null, Now.AddDays(-1), Now));
        Assert.Equal(MaintenanceErrorCodes.ProductionUnavailable, ex.Code);
        Assert.Equal(503, ex.Status);
    }

    // ── Migration ──
    public static IEnumerable<object[]> Providers() => new[] { new object[] { "SqlServer" }, new object[] { "Npgsql" } };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_CreateMaintenanceTables_AndSnapshotMatches(string provider)
    {
        using ProductionDbContext ctx = provider == "SqlServer"
            ? new SqlServerProductionDbContextFactory().CreateDbContext(Array.Empty<string>())
            : new NpgsqlProductionDbContextFactory().CreateDbContext(Array.Empty<string>());

        var snapshot = ctx.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = ctx.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        Assert.Empty(ctx.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshot.GetRelationalModel(), ctx.GetService<IDesignTimeModel>().Model.GetRelationalModel()));

        var sql = ctx.GetService<IMigrator>().GenerateScript(
            fromMigration: ctx.Database.GetMigrations().First(),
            toMigration: ctx.Database.GetMigrations().Last());
        foreach (var table in new[] { "equipment_assets", "equipment_asset_history", "maintenance_plans", "maintenance_orders" })
            Assert.Contains(provider == "SqlServer" ? $"CREATE TABLE [{table}]" : $"CREATE TABLE {table} ", sql);
        Assert.Contains("ux_equipment_assets_code", sql);
    }

    // ── Phân quyền ──
    [Fact]
    public void Endpoints_UsePermissionPolicies()
    {
        string? Policy(Type controller, string method) => controller.GetMethod(method)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy;

        Assert.Equal(ProductionPermissions.AssetsRead, Policy(typeof(AssetsController), nameof(AssetsController.Query)));
        Assert.Equal(ProductionPermissions.AssetsManage, Policy(typeof(AssetsController), nameof(AssetsController.Import)));
        Assert.Equal("InternalService", Policy(typeof(AssetsController), nameof(AssetsController.ByStation)));
        Assert.Equal(ProductionPermissions.MaintenanceManage, Policy(typeof(MaintenanceController), nameof(MaintenanceController.CreatePlan)));
        Assert.Equal(ProductionPermissions.MaintenanceRead, Policy(typeof(MaintenanceController), nameof(MaintenanceController.Reliability)));
        Assert.Equal("InternalService", Policy(typeof(MaintenanceController), nameof(MaintenanceController.CreateInternalOrder)));

        var actions = typeof(MaintenanceController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes().Any(a => a is Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute));
        Assert.All(actions, m => Assert.NotNull(m.GetCustomAttribute<AuthorizeAttribute>()?.Policy));
    }
}
