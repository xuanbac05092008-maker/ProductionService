using System.Reflection;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Moq;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using ProductionService.Infrastructure.Clients;
using Xunit;

namespace ProductionService.Tests.R45;

/// <summary>Labor Management (giờ công) + R45 tích hợp ERP theo B2MML (ProductionSchedule / ProductionPerformance).</summary>
public class R45LaborErpTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 10, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed class Orders
    {
        public readonly List<ProductionOrder> Items = new();
        public readonly Mock<IProductionOrderRepository> Mock = new();

        public Orders()
        {
            Mock.Setup(r => r.GetByIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string id, CancellationToken _) => Items.FirstOrDefault(o => o.Id.ToString("D") == id));
            Mock.Setup(r => r.GetAllAsync(It.IsAny<ProductionOrderStatus?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ProductionOrderStatus? st, string? _, string? search, CancellationToken _) => Items
                    .Where(o => st == null || o.Status == st)
                    .Where(o => search == null || o.OrderNo.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList());
            Mock.Setup(r => r.CreateAsync(It.IsAny<ProductionOrder>(), It.IsAny<CancellationToken>()))
                .Callback<ProductionOrder, CancellationToken>((o, _) => { o.Id = Guid.NewGuid(); Items.Add(o); })
                .Returns(Task.CompletedTask);
            Mock.Setup(r => r.UpdateAsync(It.IsAny<ProductionOrder>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }

        public ProductionOrder Add(string no, ProductionOrderStatus status)
        {
            var o = new ProductionOrder { Id = Guid.NewGuid(), OrderNo = no, PartId = Guid.NewGuid(), Quantity = 100, Status = status };
            Items.Add(o);
            return o;
        }
    }

    // ── Giờ công ────────────────────────────────────────────────────────────
    private static (LaborService service, List<LaborEntry> store, Orders orders, Clock clock) Labor()
    {
        var store = new List<LaborEntry>();
        var repo = new Mock<ILaborEntryRepository>();
        repo.Setup(r => r.CreateAsync(It.IsAny<LaborEntry>(), It.IsAny<CancellationToken>()))
            .Callback<LaborEntry, CancellationToken>((e, _) => store.Add(e)).Returns(Task.CompletedTask);
        repo.Setup(r => r.GetOpenByUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string u, CancellationToken _) => store.FirstOrDefault(e => e.UserId == u && e.EndUtc == null));
        repo.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => store.FirstOrDefault(e => e.Id == id));
        repo.Setup(r => r.UpdateAsync(It.IsAny<LaborEntry>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        repo.Setup(r => r.QueryAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<DateTimeOffset?>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => store.ToList());
        var orders = new Orders();
        var clock = new Clock();
        return (new LaborService(repo.Object, orders.Mock.Object, clock), store, orders, clock);
    }

    [Fact]
    public async Task Clock_In_Out_Records_Minutes_And_Blocks_Second_Open_Entry()
    {
        var (service, store, orders, clock) = Labor();
        var wo = orders.Add("WO-1", ProductionOrderStatus.InProgress);

        var entry = await service.ClockInAsync(new ClockInRequestDto { ProductionOrderId = wo.Id.ToString("D"), EmployeeCode = "NV-001" }, "u1", canManage: false);
        entry.IsOpen.Should().BeTrue();

        var again = () => service.ClockInAsync(new ClockInRequestDto { ProductionOrderId = wo.Id.ToString("D") }, "u1", false);
        (await again.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be(LaborErrorCodes.AlreadyOpen);

        clock.At = Now.AddMinutes(95);
        var closed = await service.ClockOutAsync(Guid.Parse(entry.Id), new ClockOutRequestDto(), "u1", false);
        closed!.Minutes.Should().Be(95);
        store.Single().EndUtc.Should().Be(Now.AddMinutes(95));
    }

    [Fact]
    public async Task Clock_In_Rejects_Planned_Order_And_Foreign_User_Without_Manage()
    {
        var (service, _, orders, _) = Labor();
        var planned = orders.Add("WO-P", ProductionOrderStatus.Planned);
        var running = orders.Add("WO-R", ProductionOrderStatus.Released);

        var notRunnable = () => service.ClockInAsync(new ClockInRequestDto { ProductionOrderId = planned.Id.ToString("D") }, "u1", false);
        (await notRunnable.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be(LaborErrorCodes.OrderNotRunnable);

        var forOther = () => service.ClockInAsync(new ClockInRequestDto { ProductionOrderId = running.Id.ToString("D"), UserId = "u2" }, "u1", false);
        (await forOther.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be(LaborErrorCodes.NotOwner);

        (await service.ClockInAsync(new ClockInRequestDto { ProductionOrderId = running.Id.ToString("D"), UserId = "u2" }, "sup", true))
            .UserId.Should().Be("u2");
    }

    [Fact]
    public async Task Summary_Clips_Entries_To_Range_And_Groups_By_User_And_Order()
    {
        var (service, store, orders, clock) = Labor();
        var wo = orders.Add("WO-S", ProductionOrderStatus.InProgress);
        store.Add(new LaborEntry { Id = Guid.NewGuid(), ProductionOrderId = wo.Id, UserId = "u1", StartUtc = Now.AddHours(-3), EndUtc = Now.AddHours(-1) });
        store.Add(new LaborEntry { Id = Guid.NewGuid(), ProductionOrderId = wo.Id, UserId = "u2", StartUtc = Now.AddHours(-1) }); // đang mở
        clock.At = Now.AddHours(1);

        var summary = await service.SummaryAsync(Now.AddHours(-2), Now.AddHours(2));

        summary.TotalHours.Should().Be(3); // u1: 1h trong khoảng, u2: 2h tới hiện tại
        summary.ByUser.Single(r => r.Key == "u1").Hours.Should().Be(1);
        summary.ByOrder.Single().Label.Should().Be("WO-S");
    }

    // ── ERP B2MML ───────────────────────────────────────────────────────────
    private static readonly Guid Part = Guid.NewGuid();

    private static (ErpIntegrationService service, Orders orders) Erp()
    {
        var orders = new Orders();
        var parts = new Mock<IPartDirectory>();
        parts.Setup(p => p.ResolvePartIdAsync("P-100", It.IsAny<CancellationToken>())).ReturnsAsync(Part);
        return (new ErpIntegrationService(orders.Mock.Object, parts.Object, new Clock()), orders);
    }

    private static string Schedule(params (string id, string material, string qty)[] requests) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <ProductionSchedule xmlns="http://www.mesa.org/xml/B2MML">
          <ID>PS-2026-10</ID>
          {string.Join("\n", requests.Select(r => $"""
          <ProductionRequest>
            <ID>{r.id}</ID>
            <Priority>2</Priority>
            <SegmentRequirement>
              <EarliestStartTime>2026-10-06T00:00:00Z</EarliestStartTime>
              <LatestEndTime>2026-10-08T00:00:00Z</LatestEndTime>
              <MaterialProducedRequirement>
                <MaterialDefinitionID>{r.material}</MaterialDefinitionID>
                <Quantity><QuantityString>{r.qty}</QuantityString><UnitOfMeasure>pcs</UnitOfMeasure></Quantity>
              </MaterialProducedRequirement>
            </SegmentRequirement>
          </ProductionRequest>
          """))}
        </ProductionSchedule>
        """;

    [Fact]
    public async Task Import_Creates_Planned_Orders_Is_Idempotent_And_Reports_Errors()
    {
        var (service, orders) = Erp();

        var first = await service.ImportProductionScheduleAsync(Schedule(("ERP-1", "P-100", "500"), ("ERP-2", "UNKNOWN", "10"), ("ERP-3", "P-100", "-5")), "erp");

        first.Created.Should().Be(1);
        first.Errors.Should().Be(2);
        first.Lines.Single(l => l.RequestId == "ERP-2").Message.Should().StartWith("PART_NOT_MAPPED");
        var created = orders.Items.Single();
        created.OrderNo.Should().Be("ERP-1");
        created.Quantity.Should().Be(500);
        created.Priority.Should().Be(2);
        created.DueDateUtc.Should().Be(new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero));

        var again = await service.ImportProductionScheduleAsync(Schedule(("ERP-1", "P-100", "650")), "erp");
        again.Updated.Should().Be(1);
        created.Quantity.Should().Be(650);

        created.Status = ProductionOrderStatus.Released;
        var skipped = await service.ImportProductionScheduleAsync(Schedule(("ERP-1", "P-100", "700")), "erp");
        skipped.Skipped.Should().Be(1);
        created.Quantity.Should().Be(650, "lệnh đã phát hành không bị ERP ghi đè");
    }

    [Fact]
    public async Task Import_Rejects_Dtd_And_Wrong_Root()
    {
        var (service, _) = Erp();
        const string xxe = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><ProductionSchedule>&e;</ProductionSchedule>""";

        var dtd = () => service.ImportProductionScheduleAsync(xxe, "erp");
        (await dtd.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be("B2MML_INVALID_XML");

        var root = () => service.ImportProductionScheduleAsync("<ProductionPerformance/>", "erp");
        (await root.Should().ThrowAsync<ProductionRuleException>()).Which.Code.Should().Be("B2MML_ROOT_EXPECTED");
    }

    [Fact]
    public async Task Export_Performance_Contains_Completed_Orders_With_Good_Scrap_Rework()
    {
        var (service, orders) = Erp();
        var done = orders.Add("WO-DONE", ProductionOrderStatus.Completed);
        done.GoodQty = 480; done.ScrapQty = 15; done.ReworkQty = 5; done.Unit = "pcs";
        done.ActualStartUtc = Now.AddHours(-8); done.CompletedAtUtc = Now.AddHours(-1);
        var old = orders.Add("WO-OLD", ProductionOrderStatus.Closed);
        old.CompletedAtUtc = Now.AddDays(-10);
        orders.Add("WO-RUN", ProductionOrderStatus.InProgress);

        var xml = await service.ExportProductionPerformanceAsync(Now.AddDays(-1), Now);

        var doc = XDocument.Parse(xml);
        XNamespace ns = B2mmlMapper.Namespace;
        var responses = doc.Root!.Elements(ns + "ProductionResponse").ToList();
        responses.Should().ContainSingle();
        responses[0].Element(ns + "ID")!.Value.Should().Be("WO-DONE");
        var quantities = responses[0].Descendants(ns + "Quantity")
            .ToDictionary(q => q.Element(ns + "Key")!.Value, q => q.Element(ns + "QuantityString")!.Value);
        quantities.Should().BeEquivalentTo(new Dictionary<string, string> { ["GOOD"] = "480", ["SCRAP"] = "15", ["REWORK"] = "5" });
    }

    [Fact]
    public void Part_Code_Index_Accepts_Display_Code_Stored_Code_And_PartNo()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var index = PartCodeIndex.Build(new (string?, string?, string?)[]
        {
            (a.ToString(), "PART-PN-1002", "DRW-1002"),
            (b.ToString(), "PART-X-01", null),
            (c.ToString(), "MAT-X-01", null)
        });

        index.Resolve("PART-PN-1002").Should().Be(a);
        index.Resolve("pn-1002").Should().Be(a, "ERP thường gửi mã lưu, không có tiền tố hiển thị");
        index.Resolve("DRW-1002").Should().Be(a);
        index.Resolve("X-01").Should().BeNull("hai Part cùng mã sau tiền tố — không đoán");
        index.Resolve("UNKNOWN").Should().BeNull();
    }

    [Fact]
    public void Endpoints_Use_Labor_And_Erp_Policies()
    {
        static string? Policy(Type t, string method) => t.GetMethod(method)!.GetCustomAttribute<AuthorizeAttribute>()?.Policy;

        Policy(typeof(LaborController), nameof(LaborController.ClockInAsync)).Should().Be(ProductionPermissions.LaborReport);
        Policy(typeof(LaborController), nameof(LaborController.SummaryAsync)).Should().Be(ProductionPermissions.LaborRead);
        Policy(typeof(ErpController), nameof(ErpController.ImportScheduleAsync)).Should().Be(ProductionPermissions.ErpManageOrInternal);
        Policy(typeof(ErpController), nameof(ErpController.ExportPerformanceAsync)).Should().Be(ProductionPermissions.ErpReadOrInternal);
    }
}
