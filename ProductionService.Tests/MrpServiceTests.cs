using FluentAssertions;
using Microsoft.Extensions.Options;
using ProductionService.Application.Configuration;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using Xunit;

namespace ProductionService.Tests;

public class MrpServiceTests
{
    private sealed class FakeMrpRunRepository : IMrpRunRepository
    {
        public readonly List<MrpRun> Runs = new();

        public Task<MrpRun?> GetByIdAsync(string id, CancellationToken ct = default)
            => Task.FromResult(Runs.FirstOrDefault(r => r.Id.ToString("D") == id));

        public Task<IReadOnlyList<MrpRun>> GetAllAsync(int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MrpRun>>(Runs.ToList());

        public Task CreateAsync(MrpRun model, CancellationToken ct = default)
        {
            model.Id = Guid.NewGuid();
            foreach (var s in model.Suggestions)
            {
                s.Id = Guid.NewGuid();
                s.MrpRunId = model.Id;
            }
            Runs.Add(model);
            return Task.CompletedTask;
        }

        public Task<PlannedOrderSuggestion?> GetSuggestionByIdAsync(string suggestionId, CancellationToken ct = default)
            => Task.FromResult(Runs.SelectMany(r => r.Suggestions).FirstOrDefault(s => s.Id.ToString("D") == suggestionId));

        public Task<bool> UpdateSuggestionAsync(PlannedOrderSuggestion suggestion, CancellationToken ct = default)
        {
            var existing = Runs.SelectMany(r => r.Suggestions).FirstOrDefault(s => s.Id == suggestion.Id);
            if (existing is null) return Task.FromResult(false);
            existing.Status = suggestion.Status;
            existing.CreatedProductionOrderId = suggestion.CreatedProductionOrderId;
            existing.Note = suggestion.Note;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeProductionOrderRepository : IProductionOrderRepository
    {
        public readonly List<ProductionOrder> Orders = new();

        public Task<ProductionOrder?> GetByIdAsync(string id, CancellationToken ct = default)
            => Task.FromResult(Orders.FirstOrDefault(o => o.Id.ToString("D") == id));

        public Task<IReadOnlyList<ProductionOrder>> GetAllAsync(ProductionOrderStatus? status, string? partId, string? search, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProductionOrder>>(Orders.ToList());

        public Task CreateAsync(ProductionOrder model, CancellationToken ct = default)
        {
            model.Id = Guid.NewGuid();
            Orders.Add(model);
            return Task.CompletedTask;
        }

        public Task<bool> UpdateAsync(ProductionOrder model, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetStatusAsync(string id, ProductionOrderStatus status, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(true);
        public Task<int> CountCreatedTodayAsync(CancellationToken ct = default) => Task.FromResult(Orders.Count);
    }

    private sealed class FakeBomClient : IBomCatalogClient
    {
        public readonly Dictionary<Guid, BomInfo> Boms = new();

        public Task<BomInfo?> GetActiveBomAsync(Guid partId, CancellationToken ct = default)
            => Task.FromResult(Boms.TryGetValue(partId, out var bom) ? bom : null);
    }

    private sealed class FakeStockClient : IStockLevelClient
    {
        public readonly Dictionary<Guid, decimal> Stock = new();
        public bool Configured { get; set; } = true;

        public bool IsConfigured => Configured;

        public Task<decimal> GetAvailableAsync(Guid partId, CancellationToken ct = default)
            => Task.FromResult(Configured && Stock.TryGetValue(partId, out var v) ? v : 0m);
    }

    private static (MrpService service, FakeMrpRunRepository runs, FakeProductionOrderRepository orders, FakeBomClient boms, FakeStockClient stock) CreateSut(
        string onInventoryUnavailable = MrpOptions.AssumeZeroStock)
    {
        var runs = new FakeMrpRunRepository();
        var orders = new FakeProductionOrderRepository();
        var boms = new FakeBomClient();
        var stock = new FakeStockClient();
        var options = Options.Create(new MrpOptions { OnInventoryUnavailable = onInventoryUnavailable });
        return (new MrpService(runs, orders, boms, stock, options), runs, orders, boms, stock);
    }

    [Fact]
    public async Task Run_Should_Suggest_Make_For_Net_Shortage_And_Purchase_For_Components_With_Scrap()
    {
        var (service, _, _, boms, stock) = CreateSut();

        var finishedPart = Guid.NewGuid();
        var component = Guid.NewGuid();

        stock.Stock[finishedPart] = 20;  // demand 100 → net 80
        stock.Stock[component] = 50;     // gross 80*2*1.05=168 → net 118

        boms.Boms[finishedPart] = new BomInfo(Guid.NewGuid(), new List<BomComponent>
        {
            new(component, Quantity: 2m, ScrapRatePercent: 5m)
        });

        var (result, error) = await service.RunAsync(new RunMrpRequestDto
        {
            Items = new List<MrpDemandItemDto>
            {
                new() { PartId = finishedPart.ToString("D"), Quantity = 100 }
            }
        }, "tester");

        error.Should().BeNull();
        result.Should().NotBeNull();
        result!.Status.Should().Be(nameof(MrpRunStatus.Completed));
        result.Suggestions.Should().HaveCount(2);

        var make = result.Suggestions.Single(s => s.Type == nameof(SuggestionType.Make));
        make.PartId.Should().Be(finishedPart.ToString("D"));
        make.NetRequirement.Should().Be(80);

        var purchase = result.Suggestions.Single(s => s.Type == nameof(SuggestionType.Purchase));
        purchase.PartId.Should().Be(component.ToString("D"));
        purchase.GrossRequirement.Should().Be(80m * 2m * 1.05m);
        purchase.NetRequirement.Should().Be(80m * 2m * 1.05m - 50m);
    }

    [Fact]
    public async Task Run_Should_Skip_Items_With_Sufficient_Stock()
    {
        var (service, _, _, _, stock) = CreateSut();
        var part = Guid.NewGuid();
        stock.Stock[part] = 500;

        var (result, error) = await service.RunAsync(new RunMrpRequestDto
        {
            Items = new List<MrpDemandItemDto> { new() { PartId = part.ToString("D"), Quantity = 100 } }
        }, "tester");

        error.Should().BeNull();
        result.Should().NotBeNull();
        result!.Suggestions.Should().BeEmpty("tồn kho đã đủ, không cần đề xuất");
    }

    [Fact]
    public async Task Run_With_Inventory_Off_And_Block_Mode_Should_Return_Error_Without_Persisting()
    {
        var (service, runs, _, _, stock) = CreateSut(MrpOptions.Block);
        stock.Configured = false;

        var (result, error) = await service.RunAsync(new RunMrpRequestDto
        {
            Items = new List<MrpDemandItemDto> { new() { PartId = Guid.NewGuid().ToString("D"), Quantity = 10 } }
        }, "tester");

        result.Should().BeNull();
        error.Should().Contain("Block");
        runs.Runs.Should().BeEmpty("chế độ Block không được tạo MrpRun");
    }

    [Fact]
    public async Task Run_With_Inventory_Off_And_AssumeZeroStock_Should_Complete_With_Warning()
    {
        var (service, _, _, _, stock) = CreateSut(MrpOptions.AssumeZeroStock);
        stock.Configured = false;
        var part = Guid.NewGuid();

        var (result, error) = await service.RunAsync(new RunMrpRequestDto
        {
            Items = new List<MrpDemandItemDto> { new() { PartId = part.ToString("D"), Quantity = 30 } }
        }, "tester");

        error.Should().BeNull();
        result.Should().NotBeNull();
        result!.Status.Should().Be(nameof(MrpRunStatus.Completed));
        result.Error.Should().Contain("tồn kho = 0", "phải cảnh báo người dùng rằng đề xuất có thể dư");
        result.Suggestions.Single().NetRequirement.Should().Be(30, "tồn coi như 0 nên net = toàn bộ demand");
    }

    [Fact]
    public async Task Approve_Make_Suggestion_Should_Create_Production_Order()
    {
        var (service, _, orders, _, _) = CreateSut();
        var part = Guid.NewGuid();

        var (run, _) = await service.RunAsync(new RunMrpRequestDto
        {
            Items = new List<MrpDemandItemDto> { new() { PartId = part.ToString("D"), Quantity = 30 } }
        }, "tester");

        var suggestionId = run!.Suggestions.Single().Id;
        var approved = await service.ApproveSuggestionAsync(suggestionId);

        approved.Should().NotBeNull();
        approved!.Status.Should().Be(nameof(SuggestionStatus.Approved));
        approved.CreatedProductionOrderId.Should().NotBeNullOrEmpty();

        orders.Orders.Should().ContainSingle();
        orders.Orders[0].PartId.Should().Be(part);
        orders.Orders[0].Quantity.Should().Be(30);
        orders.Orders[0].Status.Should().Be(ProductionOrderStatus.Planned);
    }

    [Fact]
    public async Task Approve_Twice_Should_Fail_Second_Time()
    {
        var (service, _, _, _, _) = CreateSut();
        var part = Guid.NewGuid();

        var (run, _) = await service.RunAsync(new RunMrpRequestDto
        {
            Items = new List<MrpDemandItemDto> { new() { PartId = part.ToString("D"), Quantity = 10 } }
        }, "tester");

        var suggestionId = run!.Suggestions.Single().Id;
        (await service.ApproveSuggestionAsync(suggestionId)).Should().NotBeNull();
        (await service.ApproveSuggestionAsync(suggestionId)).Should().BeNull("đề xuất đã duyệt không được duyệt lại");
    }
}
