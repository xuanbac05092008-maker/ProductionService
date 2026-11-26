using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.Reporting;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R19;

/// <summary>R19 — PR26 báo cáo oee/production/downtime (JSON, .xlsx), số liệu khớp PR18.</summary>
public class R19ReportTests
{
    private static readonly Guid Line = Guid.NewGuid(), M1 = Guid.NewGuid(), M2 = Guid.NewGuid(), ShiftA = Guid.NewGuid(), ShiftB = Guid.NewGuid();
    private static readonly DateTimeOffset Day0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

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
        public Task<IReadOnlyList<ShiftWindow>> GetPlannedWindowsAsync(Guid stationId, DateOnly from, DateOnly to, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ShiftWindow>>(new[] { new ShiftWindow(ShiftA, "A", new DateOnly(2026, 10, 5), Day0.AddHours(6), Day0.AddHours(14), Array.Empty<BreakWindow>()) });
        public Task<decimal?> GetPriSecAsync(Guid stationId, Guid partId, DateOnly at, CancellationToken ct = default) => Task.FromResult<decimal?>(null);
    }

    private static OeeResult R(Guid station, Guid shift, string code, int pbt, int apt, decimal pq, decimal gq, decimal sq)
    {
        var r = new OeeResult { StationId = station, ShiftConfigId = shift, ShiftCode = code, ShiftDate = new DateOnly(2026, 10, 5),
            PeriodStartUtc = Day0.AddHours(code == "A" ? 6 : 14), PotSec = pbt, PbtSec = pbt, AptSec = apt, AdotSec = pbt - apt, PriQtySec = apt * 0.8m,
            ProducedQty = pq, GoodQty = gq, ScrapQty = sq };
        OeeCalculator.ApplyRatios(r);
        return r;
    }

    private static (ReportService Reports, OeeService Oee) Create()
    {
        var results = new List<OeeResult>
        {
            R(M1, ShiftA, "A", 27000, 25200, 800, 776, 24), R(M1, ShiftB, "B", 27000, 20000, 600, 590, 10), R(M2, ShiftA, "A", 10000, 5000, 100, 100, 0)
        };
        var repo = new Mock<IOeeResultRepository>();
        repo.Setup(r => r.QueryAsync(It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(results);
        var events = new Mock<IEquipmentStateRepository>();
        events.Setup(e => e.QueryAsync(It.IsAny<Guid?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), null, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid? s, DateTimeOffset f, DateTimeOffset t, EquipmentState? _, bool _, CancellationToken _) => new[]
            {
                new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = s!.Value, State = EquipmentState.Down, StartedAtUtc = Day0.AddHours(7), EndedAtUtc = Day0.AddHours(7.5), LossReasonId = SystemLossReasons.Unassigned }
            });
        var counts = new Mock<IProductionCountRepository>();
        counts.Setup(c => c.QueryAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<ProductionCount>());
        var exec = new Mock<IWorkOrderExecutionRepository>();
        exec.Setup(x => x.GetStationReportsAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ProductionReport>());
        var master = new Master();
        var oee = new OeeService(master, repo.Object, events.Object, counts.Object, exec.Object, Mock.Of<IProductionOrderRepository>(), Mock.Of<ILossReasonDirectory>(),
            new StaticOeeSettingsProvider(new OeeRuntimeOptions()), new OeeRecalcQueue(), new Clock(), NullLogger<OeeService>.Instance);
        return (new ReportService(oee, repo.Object, master), oee);
    }

    private static object? Cell(ReportTable t, int row, string column) => t.Rows[row][t.Columns.ToList().IndexOf(column)];

    [Fact]
    public async Task OeeReport_ByStation_MatchesSummary()
    {
        var (reports, oee) = Create();
        var table = await reports.BuildAsync("oee", Day0, Day0.AddDays(1), "Station");
        var summary = await oee.SummaryAsync(Day0, Day0.AddDays(1), "Station", null);

        table.Rows.Should().HaveCount(2);
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var s = summary.Single(x => x.SubjectCode == (string)Cell(table, i, "group")!);
            ((decimal?)Cell(table, i, "availability")).Should().Be(s.Availability);
            ((decimal?)Cell(table, i, "oee")).Should().Be(s.Oee);
            ((int)Cell(table, i, "pbtSec")!).Should().Be(s.PbtSec);
        }
    }

    [Fact]
    public async Task ProductionReport_ByLineAndShift()
    {
        var (reports, _) = Create();
        var line = await reports.BuildAsync("production", Day0, Day0.AddDays(1), "Line");
        line.Rows.Should().ContainSingle();
        (Cell(line, 0, "group"), Cell(line, 0, "producedQty"), Cell(line, 0, "scrapQty")).Should().Be(("L1", 1500m, 34m));

        var shift = await reports.BuildAsync("production", Day0, Day0.AddDays(1), "Shift");
        shift.Rows.Select(r => r[0]).Should().Equal("2026-10-05 A", "2026-10-05 B");
    }

    [Fact]
    public async Task DowntimeReport_FromLossSlices()
    {
        var (reports, _) = Create();
        var table = await reports.BuildAsync("downtime", Day0, Day0.AddDays(1), "Station");
        table.Rows.Should().HaveCount(2);
        table.Rows.Should().OnlyContain(r => (decimal)r[4]! == 30m && (int)r[5]! == 1);
    }

    [Theory]
    [InlineData("mtbf", "Station", ReportErrorCodes.InvalidType)]
    [InlineData("oee", "Week", ReportErrorCodes.InvalidGroupBy)]
    public async Task Validation_400(string type, string groupBy, string code)
    {
        var ex = await FluentActions.Awaiting(() => Create().Reports.BuildAsync(type, Day0, Day0.AddDays(1), groupBy)).Should().ThrowAsync<ProductionRuleException>();
        (ex.Which.Code, ex.Which.Status).Should().Be((code, 400));
    }

    [Fact]
    public async Task Controller_Xlsx_IsValidSpreadsheet_WithHeaderAndNumbers()
    {
        var (reports, _) = Create();
        var result = await new ReportsController(reports).Get("oee", Day0, Day0.AddDays(1), "Station", "xlsx");
        var file = result.Should().BeOfType<FileContentResult>().Subject;
        file.ContentType.Should().Be(XlsxWriter.ContentType);

        using var zip = new ZipArchive(new MemoryStream(file.FileContents));
        zip.Entries.Select(e => e.FullName).Should().Contain(new[] { "[Content_Types].xml", "xl/workbook.xml", "xl/worksheets/sheet1.xml", "xl/styles.xml" });
        foreach (var entry in zip.Entries) XDocument.Load(entry.Open());   // XML hợp lệ

        var sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var rows = sheet.Descendants(Ns + "row").ToList();
        rows.Should().HaveCount(3);
        rows[0].Descendants(Ns + "t").Select(t => t.Value).Should().StartWith(new[] { "group", "availability" });
        var availability = rows[1].Elements(Ns + "c").Single(c => (string)c.Attribute("r")! == "B2");
        availability.Attribute("t").Should().BeNull("số ghi dạng số");
        decimal.Parse(availability.Element(Ns + "v")!.Value, System.Globalization.CultureInfo.InvariantCulture).Should().BeInRange(0, 1);
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    public void Xlsx_ColumnNames(int index, string name) => XlsxWriter.Column(index).Should().Be(name);

    [Fact]
    public void Endpoint_RequiresOeeRead()
        => typeof(ReportsController).GetMethod(nameof(ReportsController.Get))!.GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(ProductionPermissions.OeeRead);
}
