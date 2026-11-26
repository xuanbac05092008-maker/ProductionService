using Microsoft.Extensions.Options;
using ProductionService.Application.Configuration;
using ProductionService.Application.DTOs;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;

namespace ProductionService.Application.Services;

/// <summary>
/// MRP engine v2 (R44) — nổ BOM đa cấp, lot-for-lot:
///   - Mỗi Part lấy tồn khả dụng một lần; tồn được trừ dần giữa các nhu cầu/cấp (không đếm trùng).
///   - Part gốc hoặc Part có BOM hiệu lực: net = gross − tồn còn lại → đề xuất Make, rồi nổ tiếp BOM cho phần net.
///   - Part lá (không có BOM): đề xuất Purchase.
///   - Thành phần: gross = netCha × lượng/đơn vị × (1 + scrap%); chỉ dòng UseType=Consumed, mỗi nhóm thay thế lấy dòng chính (R46).
///   - Đề xuất cùng (Part, loại, hạn) được gộp. BOM vòng lặp hoặc sâu quá <see cref="MaxBomDepth"/> cấp → run Failed.
/// Khi module Kho tắt: hành vi theo Mrp:OnInventoryUnavailable (AssumeZeroStock | Block).
/// Năng lực máy được xử lý ở <see cref="ScheduleService.AutoScheduleAsync"/>.
/// </summary>
public class MrpService
{
    private readonly IMrpRunRepository _mrpRunRepository;
    private readonly IProductionOrderRepository _productionOrderRepository;
    private readonly IBomCatalogClient _bomClient;
    private readonly IStockLevelClient _stockClient;
    private readonly MrpOptions _options;
    public const int MaxBomDepth = 20;

    public MrpService(
        IMrpRunRepository mrpRunRepository,
        IProductionOrderRepository productionOrderRepository,
        IBomCatalogClient bomClient,
        IStockLevelClient stockClient,
        IOptions<MrpOptions> options)
    {
        _mrpRunRepository = mrpRunRepository;
        _productionOrderRepository = productionOrderRepository;
        _bomClient = bomClient;
        _stockClient = stockClient;
        _options = options.Value;
    }

    public async Task<(MrpRunDto? Run, string? Error)> RunAsync(RunMrpRequestDto request, string? userId, CancellationToken ct = default)
    {
        if (request.Items.Count == 0)
            return (null, "At least one demand item is required.");

        if (!_stockClient.IsConfigured &&
            string.Equals(_options.OnInventoryUnavailable, MrpOptions.Block, StringComparison.OrdinalIgnoreCase))
        {
            return (null, "Module Kho đang tắt và Mrp:OnInventoryUnavailable=Block — không thể chạy MRP. " +
                          "Bật lại InventoryService:BaseUrl hoặc chuyển cấu hình sang AssumeZeroStock.");
        }

        var run = new MrpRun { RequestedByUserId = userId };

        try
        {
            var explosion = new Explosion(_bomClient, _stockClient);
            foreach (var item in request.Items)
            {
                if (!Guid.TryParse(item.PartId, out var partId) || item.Quantity <= 0)
                    continue;
                await explosion.ExplodeAsync(partId, item.Quantity, item.DueDateUtc, level: 0, new HashSet<Guid>(), ct);
            }
            run.Suggestions.AddRange(explosion.Suggestions);

            run.Status = MrpRunStatus.Completed;

            if (!_stockClient.IsConfigured)
                run.Error = "Cảnh báo: module Kho đang tắt — MRP coi tồn kho = 0 (AssumeZeroStock), đề xuất có thể dư.";
        }
        catch (Exception ex)
        {
            run.Status = MrpRunStatus.Failed;
            run.Error = ex.Message;
        }

        await _mrpRunRepository.CreateAsync(run, ct);
        return (Map(run), null);
    }

    /// <summary>Trạng thái một lần nổ BOM: tồn còn lại và BOM đã tải theo Part, đề xuất đã gộp.</summary>
    private sealed class Explosion
    {
        private readonly IBomCatalogClient _bomClient;
        private readonly IStockLevelClient _stockClient;
        private readonly Dictionary<Guid, decimal> _remainingStock = new();
        private readonly Dictionary<Guid, BomInfo?> _boms = new();
        private readonly Dictionary<(Guid, SuggestionType, DateTimeOffset?), PlannedOrderSuggestion> _merged = new();

        public Explosion(IBomCatalogClient bomClient, IStockLevelClient stockClient)
        {
            _bomClient = bomClient;
            _stockClient = stockClient;
        }

        public IEnumerable<PlannedOrderSuggestion> Suggestions => _merged.Values;

        public async Task ExplodeAsync(Guid partId, decimal gross, DateTimeOffset? due, int level, HashSet<Guid> path, CancellationToken ct)
        {
            if (level > MaxBomDepth)
                throw new InvalidOperationException($"BOM sâu quá {MaxBomDepth} cấp tại Part {partId:D}.");
            if (!path.Add(partId))
                throw new InvalidOperationException($"BOM vòng lặp tại Part {partId:D}.");

            try
            {
                if (!_remainingStock.TryGetValue(partId, out var stock))
                    stock = Math.Max(0m, await _stockClient.GetAvailableAsync(partId, ct));
                var used = Math.Min(stock, gross);
                _remainingStock[partId] = stock - used;
                var net = gross - used;
                if (net <= 0) return; // tồn đủ, không cần đề xuất

                if (!_boms.TryGetValue(partId, out var bom))
                    _boms[partId] = bom = await _bomClient.GetActiveBomAsync(partId, ct);
                var components = bom is null ? Array.Empty<BomComponent>() : RequirementComponents(bom.Components);

                var type = level == 0 || components.Count > 0 ? SuggestionType.Make : SuggestionType.Purchase;
                var key = (partId, type, due);
                if (_merged.TryGetValue(key, out var existing))
                {
                    existing.GrossRequirement += gross;
                    existing.AvailableStock += used;
                    existing.NetRequirement += net;
                }
                else
                {
                    _merged[key] = new PlannedOrderSuggestion
                    {
                        PartId = partId,
                        Type = type,
                        GrossRequirement = gross,
                        AvailableStock = used,
                        NetRequirement = net,
                        DueDateUtc = due,
                        Note = level > 0 ? $"BOM level {level}" : null
                    };
                }

                foreach (var component in components)
                {
                    var componentGross = net * component.Quantity * (1 + component.ScrapRatePercent / 100m);
                    await ExplodeAsync(component.ComponentPartId, componentGross, due, level + 1, path, ct);
                }
            }
            finally
            {
                path.Remove(partId);
            }
        }
    }

    /// <summary>R46: chỉ dòng Consumed; mỗi nhóm thay thế lấy dòng có Position nhỏ nhất.</summary>
    internal static IReadOnlyList<BomComponent> RequirementComponents(IReadOnlyList<BomComponent> components)
    {
        var consumed = components.Where(c => string.Equals(c.UseType, "Consumed", StringComparison.OrdinalIgnoreCase)).ToList();
        var primaries = consumed
            .Where(c => !string.IsNullOrWhiteSpace(c.AlternateGroup))
            .GroupBy(c => c.AlternateGroup!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(c => c.Position).First())
            .ToHashSet();
        return consumed.Where(c => string.IsNullOrWhiteSpace(c.AlternateGroup) || primaries.Contains(c)).ToList();
    }

    public async Task<MrpRunDto?> GetRunAsync(string id, CancellationToken ct = default)
    {
        var run = await _mrpRunRepository.GetByIdAsync(id, ct);
        return run is null ? null : Map(run);
    }

    public async Task<IReadOnlyList<MrpRunDto>> GetRunsAsync(int limit, CancellationToken ct = default)
        => (await _mrpRunRepository.GetAllAsync(limit, ct)).Select(Map).ToList();

    /// <summary>
    /// Duyệt đề xuất: Make → tạo ProductionOrder (Planned); Purchase → đánh dấu Approved
    /// (Purchase Request nằm ngoài phạm vi v1 — ghi chú vào Note).
    /// </summary>
    public async Task<PlannedOrderSuggestionDto?> ApproveSuggestionAsync(string suggestionId, CancellationToken ct = default)
    {
        var suggestion = await _mrpRunRepository.GetSuggestionByIdAsync(suggestionId, ct);
        if (suggestion is null || suggestion.Status != SuggestionStatus.Open) return null;

        if (suggestion.Type == SuggestionType.Make)
        {
            var seq = await _productionOrderRepository.CountCreatedTodayAsync(ct) + 1;
            var order = new ProductionOrder
            {
                OrderNo = $"WO-{DateTimeOffset.UtcNow:yyyyMMdd}-{seq:D4}",
                PartId = suggestion.PartId,
                Quantity = suggestion.NetRequirement,
                DueDateUtc = suggestion.DueDateUtc,
                MrpSuggestionId = suggestion.Id,
                Note = $"Created from MRP run {suggestion.MrpRunId:D}"
            };
            await _productionOrderRepository.CreateAsync(order, ct);
            suggestion.CreatedProductionOrderId = order.Id;
        }
        else
        {
            suggestion.Note = "Approved for purchase — Purchase Request module chưa nằm trong phạm vi v1.";
        }

        suggestion.Status = SuggestionStatus.Approved;
        var ok = await _mrpRunRepository.UpdateSuggestionAsync(suggestion, ct);
        return ok ? MapSuggestion(suggestion) : null;
    }

    public async Task<PlannedOrderSuggestionDto?> RejectSuggestionAsync(string suggestionId, string? note, CancellationToken ct = default)
    {
        var suggestion = await _mrpRunRepository.GetSuggestionByIdAsync(suggestionId, ct);
        if (suggestion is null || suggestion.Status != SuggestionStatus.Open) return null;

        suggestion.Status = SuggestionStatus.Rejected;
        if (!string.IsNullOrWhiteSpace(note)) suggestion.Note = note.Trim();

        var ok = await _mrpRunRepository.UpdateSuggestionAsync(suggestion, ct);
        return ok ? MapSuggestion(suggestion) : null;
    }

    private static MrpRunDto Map(MrpRun m) => new()
    {
        Id = m.Id.ToString("D"),
        RunAtUtc = m.RunAtUtc,
        RequestedByUserId = m.RequestedByUserId,
        Status = m.Status.ToString(),
        Error = m.Error,
        Suggestions = m.Suggestions.Select(MapSuggestion).ToList()
    };

    internal static PlannedOrderSuggestionDto MapSuggestion(PlannedOrderSuggestion s) => new()
    {
        Id = s.Id.ToString("D"),
        MrpRunId = s.MrpRunId.ToString("D"),
        PartId = s.PartId.ToString("D"),
        Type = s.Type.ToString(),
        GrossRequirement = s.GrossRequirement,
        AvailableStock = s.AvailableStock,
        NetRequirement = s.NetRequirement,
        DueDateUtc = s.DueDateUtc,
        Status = s.Status.ToString(),
        CreatedProductionOrderId = s.CreatedProductionOrderId?.ToString("D"),
        Note = s.Note
    };
}
