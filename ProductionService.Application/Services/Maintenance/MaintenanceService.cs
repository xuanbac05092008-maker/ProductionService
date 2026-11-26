using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Application.DTOs.Maintenance;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services.Maintenance;

/// <summary>R20b–c — GS5–GS12: kế hoạch, lệnh bảo trì, lịch chung, báo cáo và MTBF/MTTR.</summary>
public class MaintenanceService
{
    public const int MaxReportRows = 100_000;

    private readonly IMaintenanceStore _store;
    private readonly IProductionServiceClient _production;
    private readonly IMaintenanceExcel _excel;
    private readonly TimeProvider _time;

    public MaintenanceService(IMaintenanceStore store, IProductionServiceClient production, IMaintenanceExcel excel, TimeProvider time)
    {
        _store = store;
        _production = production;
        _excel = excel;
        _time = time;
    }

    // ── Kế hoạch (GS5) ──
    public async Task<IReadOnlyList<MaintenancePlanDto>> QueryPlansAsync(Guid? assetId, bool activeOnly, CancellationToken ct = default)
        => (await _store.QueryPlansAsync(assetId, activeOnly, ct)).Select(Map).ToList();

    public async Task<MaintenancePlanDto?> GetPlanAsync(Guid id, CancellationToken ct = default)
        => await _store.GetPlanAsync(id, ct) is { } p ? Map(p) : null;

    public async Task<MaintenancePlanDto> CreatePlanAsync(UpsertPlanRequest request, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var plan = new MaintenancePlan { Id = Guid.NewGuid(), CreatedAtUtc = now };
        Apply(plan, request, now);
        MaintenanceRules.ValidatePlan(plan, await _store.GetPlanByCodeAsync(plan.Code, ct));
        if (await _store.GetAssetAsync(plan.AssetId, ct) is null)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.NoAssetOnStation, "Không tìm thấy tài sản.", 404);

        plan.NextDueAtUtc = MaintenanceRules.NextDue(plan, now);
        _store.AddPlan(plan);
        await _store.SaveChangesAsync(ct);
        return Map(plan);
    }

    public async Task<MaintenancePlanDto?> UpdatePlanAsync(Guid id, UpsertPlanRequest request, CancellationToken ct = default)
    {
        var plan = await _store.GetPlanAsync(id, ct);
        if (plan is null) return null;
        var now = _time.GetUtcNow();
        Apply(plan, request, now);
        MaintenanceRules.ValidatePlan(plan, await _store.GetPlanByCodeAsync(plan.Code, ct));
        plan.NextDueAtUtc = MaintenanceRules.NextDue(plan, now);
        await _store.SaveChangesAsync(ct);
        return Map(plan);
    }

    public async Task<bool> DeletePlanAsync(Guid id, CancellationToken ct = default)
    {
        var plan = await _store.GetPlanAsync(id, ct);
        if (plan is null) return false;
        _store.RemovePlan(plan);
        await _store.SaveChangesAsync(ct);
        return true;
    }

    // ── Lệnh (GS6–GS9) ──
    public async Task<IReadOnlyList<MaintenanceOrderDto>> QueryOrdersAsync(OrderQuery query, CancellationToken ct = default)
        => (await _store.QueryOrdersAsync(query, ct)).Select(Map).ToList();

    public async Task<MaintenanceOrderDto?> GetOrderAsync(Guid id, CancellationToken ct = default)
        => await _store.GetOrderAsync(id, ct) is { } o ? Map(o) : null;

    public async Task<MaintenanceOrderDto> CreateOrderAsync(CreateOrderRequest request, string? userId, CancellationToken ct = default)
    {
        var asset = await ResolveAssetAsync(request.AssetId, request.StationId, ct);
        var now = _time.GetUtcNow();
        var plan = request.PlanId is { } planId ? await _store.GetPlanAsync(planId, ct) : null;

        var order = new MaintenanceOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = MaintenanceRules.NextOrderNo(now, await _store.CountOrdersCreatedOnAsync(now, ct)),
            AssetId = asset.Id,
            StationIdSnapshot = asset.StationId,
            PlanId = plan?.Id,
            Type = Enum.TryParse<MaintenanceOrderType>(request.Type, true, out var type) ? type : MaintenanceOrderType.Corrective,
            Priority = request.Priority is >= 1 and <= 5 ? request.Priority : 3,
            DueAtUtc = plan?.NextDueAtUtc,
            RequestedAtUtc = now,
            RequestedByUserId = userId,
            AssignedToUserId = request.AssignedToUserId,
            StateEventId = request.StateEventId,
            Findings = request.Findings,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        _store.AddOrder(order);
        await _store.SaveChangesAsync(ct);
        return Map(order);
    }

    /// <summary>GS9 — lệnh dự đoán từ tín hiệu AI; idempotent theo <c>aiSignalId</c>.</summary>
    public async Task<MaintenanceOrderDto> CreateInternalOrderAsync(InternalOrderRequest request, CancellationToken ct = default)
    {
        var existing = (await _store.QueryOrdersAsync(new OrderQuery(null, null, null, null, null, null), ct))
            .FirstOrDefault(o => o.AiSignalId == request.AiSignalId);
        if (existing is not null) return Map(existing);

        var dto = await CreateOrderAsync(new CreateOrderRequest(null, request.StationId, null, request.Type, request.Priority, null, request.Findings, null),
            "ai-signal", ct);
        var order = await _store.GetOrderAsync(dto.Id, ct);
        if (order is not null)
        {
            order.AiSignalId = request.AiSignalId;
            await _store.SaveChangesAsync(ct);
        }
        return Map(order!);
    }

    public Task<MaintenanceOrderDto?> StartOrderAsync(Guid id, CancellationToken ct = default)
        => MutateOrderAsync(id, (order, asset, _) => MaintenanceRules.Start(order, asset, _time.GetUtcNow()), ct);

    public Task<MaintenanceOrderDto?> CompleteOrderAsync(Guid id, CompleteOrderRequest request, CancellationToken ct = default)
        => MutateOrderAsync(id, (order, asset, plan) =>
            MaintenanceRules.Complete(order, asset, plan, request.ActionTaken, request.ChecklistResult, _time.GetUtcNow()), ct);

    public Task<MaintenanceOrderDto?> CancelOrderAsync(Guid id, CancellationToken ct = default)
        => MutateOrderAsync(id, (order, asset, _) => MaintenanceRules.Cancel(order, asset, _time.GetUtcNow()), ct);

    // ── Lịch chung (GS10) ──
    public async Task<IReadOnlyList<MaintenanceCalendarEntryDto>> CalendarAsync(int year, Guid? assetId, bool includeCalibrations,
        CancellationToken ct = default)
    {
        if (year is < 2000 or > 2100) throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidRange, "Năm không hợp lệ.", 400);
        var from = new DateTimeOffset(new DateTime(year, 1, 1), TimeSpan.Zero);
        var to = from.AddYears(1);
        var entries = new List<MaintenanceCalendarEntryDto>();

        var assets = (await _store.QueryAssetsAsync(new AssetQuery(null, null, null, 1, int.MaxValue), ct)).Items.ToDictionary(a => a.Id);
        string Code(Guid id) => assets.TryGetValue(id, out var a) ? a.AssetCode : id.ToString("D");

        // Mốc dự kiến của kế hoạch theo lịch
        foreach (var plan in (await _store.QueryPlansAsync(assetId, activeOnly: true, ct))
                     .Where(p => p.TriggerType == MaintenanceTriggerType.Calendar && p.IntervalDays > 0 && p.NextDueAtUtc is not null))
        {
            for (var due = plan.NextDueAtUtc!.Value; due < to; due = due.AddDays(plan.IntervalDays!.Value))
                if (due >= from)
                    entries.Add(new MaintenanceCalendarEntryDto(DateOnly.FromDateTime(due.UtcDateTime), "Maintenance", plan.Id, Code(plan.AssetId),
                        due < _time.GetUtcNow() ? "Overdue" : "Planned"));
        }

        // Lệnh đã tạo trong năm
        foreach (var order in await _store.QueryOrdersAsync(new OrderQuery(assetId, null, null, null, from, to), ct))
            entries.Add(new MaintenanceCalendarEntryDto(DateOnly.FromDateTime((order.CompletedAtUtc ?? order.RequestedAtUtc).UtcDateTime), "Maintenance",
                order.Id, Code(order.AssetId), order.Status.ToString()));

        if (includeCalibrations)
            foreach (var c in await _store.GetCalibrationDueAsync(year, ct))
                entries.Add(new MaintenanceCalendarEntryDto(DateOnly.FromDateTime(c.DueDateUtc.UtcDateTime), "Calibration", c.GageId, c.GageCode, c.Status));

        return entries.OrderBy(e => e.Date).ThenBy(e => e.AssetOrGageCode).ToList();
    }

    // ── Báo cáo (GS11) ──
    public async Task<(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<object?>> Rows)> ReportAsync(DateTimeOffset from, DateTimeOffset to,
        string groupBy, CancellationToken ct = default)
    {
        if (from >= to) throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidRange, "from phải trước to.", 400);
        var mode = groupBy.ToLowerInvariant();
        if (mode is not ("asset" or "month")) throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidRange, "groupBy phải là Asset|Month.", 400);

        var orders = await _store.QueryOrdersAsync(new OrderQuery(null, null, null, null, from, to), ct);
        if (orders.Count > MaxReportRows) throw new MaintenanceRuleException(MaintenanceErrorCodes.TooManyRows, "Báo cáo quá lớn.", 413);
        var assets = (await _store.GetAssetsAsync(orders.Select(o => o.AssetId).Distinct().ToList(), ct)).ToDictionary(a => a.Id);

        var headers = new[] { "group", "plannedOrders", "onTime", "late", "openOverdue", "correctiveOrders", "repairHours" };
        var rows = orders.GroupBy(o => mode == "asset"
                ? (assets.TryGetValue(o.AssetId, out var a) ? a.AssetCode : o.AssetId.ToString("D"))
                : $"{o.RequestedAtUtc:yyyy-MM}")
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var preventive = g.Where(o => o.Type == MaintenanceOrderType.Preventive).ToList();
                var done = preventive.Where(o => o.Status == MaintenanceOrderStatus.Done).ToList();
                var repairs = g.Where(o => o.Type != MaintenanceOrderType.Preventive && o.Status == MaintenanceOrderStatus.Done
                                           && o.StartedAtUtc is not null && o.CompletedAtUtc is not null)
                    .Sum(o => (o.CompletedAtUtc!.Value - o.StartedAtUtc!.Value).TotalHours);
                return (IReadOnlyList<object?>)new object?[]
                {
                    g.Key,
                    preventive.Count,
                    done.Count(o => o.DueAtUtc is null || o.CompletedAtUtc <= o.DueAtUtc),
                    done.Count(o => o.DueAtUtc is not null && o.CompletedAtUtc > o.DueAtUtc),
                    preventive.Count(o => o.Status is MaintenanceOrderStatus.Open or MaintenanceOrderStatus.InProgress && o.DueAtUtc < to),
                    g.Count(o => o.Type != MaintenanceOrderType.Preventive),
                    Math.Round(repairs, 2)
                };
            }).ToList();
        return (headers, rows);
    }

    public async Task<byte[]> ReportXlsxAsync(DateTimeOffset from, DateTimeOffset to, string groupBy, CancellationToken ct = default)
    {
        var (headers, rows) = await ReportAsync(from, to, groupBy, ct);
        return _excel.WriteTable("maintenance", headers, rows);
    }

    // ── MTBF / MTTR (GS12) ──
    public async Task<ReliabilityDto?> ReliabilityAsync(Guid? assetId, Guid? stationId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default)
    {
        if (from >= to) throw new MaintenanceRuleException(MaintenanceErrorCodes.InvalidRange, "from phải trước to.", 400);
        var asset = assetId is { } id ? await _store.GetAssetAsync(id, ct)
            : stationId is { } s ? await _store.GetActiveAssetOnStationAsync(s, ct) : null;
        if (asset is null) return null;
        var station = asset.StationId ?? stationId;
        if (station is null)
            throw new MaintenanceRuleException(MaintenanceErrorCodes.NoAssetOnStation, "Tài sản chưa gắn vị trí nên không tính được MTBF.", 422);

        var breakdowns = await _production.GetBreakdownsAsync(station.Value, from, to, ct);
        var aptSec = (await _production.GetOeeResultsAsync(station.Value, from, to, ct)).Sum(r => (double)r.AptSec);
        var corrective = (await _store.QueryOrdersAsync(new OrderQuery(asset.Id, null, MaintenanceOrderStatus.Done, null, from, to), ct))
            .Where(o => o.Type != MaintenanceOrderType.Preventive).ToList();

        var result = MaintenanceRules.Reliability(breakdowns, corrective, aptSec);
        return new ReliabilityDto(result.Failures, result.MtbfHours, result.MttrHours, result.BreakdownDowntimeSec);
    }

    /// <summary>Quy tắc 1 — quét hạn (job 6 giờ): trả về các kế hoạch đến hạn/quá hạn để phát sự kiện.</summary>
    public async Task<IReadOnlyList<(MaintenancePlan Plan, EquipmentAsset Asset, MaintenanceDueState State)>> ScanDueAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var due = new List<(MaintenancePlan, EquipmentAsset, MaintenanceDueState)>();
        foreach (var plan in await _store.QueryPlansAsync(null, activeOnly: true, ct))
        {
            var asset = await _store.GetAssetAsync(plan.AssetId, ct);
            if (asset is null) continue;

            double? runHours = null;
            if (plan.TriggerType == MaintenanceTriggerType.RunHours && asset.StationId is { } station)
            {
                try
                {
                    var since = plan.LastDoneAtUtc ?? now.AddYears(-1);
                    runHours = (await _production.GetOeeResultsAsync(station, since, now, ct)).Sum(r => r.AptSec) / 3600d;
                }
                catch (MaintenanceRuleException)
                {
                    continue; // ProductionService tắt: bỏ qua trigger giờ chạy (quy tắc 3)
                }
            }

            if (plan.TriggerType == MaintenanceTriggerType.Calendar && plan.NextDueAtUtc is null)
                plan.NextDueAtUtc = MaintenanceRules.NextDue(plan, now);

            var state = MaintenanceRules.DueState(plan, now, runHours);
            if (state != MaintenanceDueState.None) due.Add((plan, asset, state));
        }
        await _store.SaveChangesAsync(ct);
        return due;
    }

    private async Task<MaintenanceOrderDto?> MutateOrderAsync(Guid id, Action<MaintenanceOrder, EquipmentAsset, MaintenancePlan?> change,
        CancellationToken ct)
    {
        var order = await _store.GetOrderAsync(id, ct);
        if (order is null) return null;
        var asset = await _store.GetAssetAsync(order.AssetId, ct)
                    ?? throw new MaintenanceRuleException(MaintenanceErrorCodes.NoAssetOnStation, "Không tìm thấy tài sản của lệnh.", 404);
        var plan = order.PlanId is { } planId ? await _store.GetPlanAsync(planId, ct) : null;

        change(order, asset, plan);
        await _store.SaveChangesAsync(ct);
        return Map(order);
    }

    private async Task<EquipmentAsset> ResolveAssetAsync(Guid? assetId, Guid? stationId, CancellationToken ct)
    {
        if (assetId is { } id)
            return await _store.GetAssetAsync(id, ct) ?? throw new MaintenanceRuleException(MaintenanceErrorCodes.NoAssetOnStation, "Không tìm thấy tài sản.", 404);
        if (stationId is { } station)
            return await _store.GetActiveAssetOnStationAsync(station, ct)
                   ?? throw new MaintenanceRuleException(MaintenanceErrorCodes.NoAssetOnStation, "Vị trí chưa gắn tài sản nào.");
        throw new MaintenanceRuleException(MaintenanceErrorCodes.NoAssetOnStation, "Cần assetId hoặc stationId.", 400);
    }

    private static void Apply(MaintenancePlan plan, UpsertPlanRequest r, DateTimeOffset now)
    {
        plan.AssetId = r.AssetId;
        plan.Code = r.Code?.Trim() ?? "";
        plan.Name = r.Name?.Trim() ?? "";
        plan.TriggerType = Enum.TryParse<MaintenanceTriggerType>(r.TriggerType, true, out var t) ? t : MaintenanceTriggerType.Calendar;
        plan.IntervalDays = r.IntervalDays;
        plan.IntervalRunHours = r.IntervalRunHours;
        plan.LeadDays = r.LeadDays;
        plan.ChecklistJson = r.ChecklistJson;
        plan.LastDoneAtUtc = r.LastDoneAtUtc ?? plan.LastDoneAtUtc;
        plan.IsActive = r.IsActive;
        plan.UpdatedAtUtc = now;
    }

    internal static MaintenancePlanDto Map(MaintenancePlan p) => new(p.Id, p.AssetId, p.Code, p.Name, p.TriggerType.ToString(), p.IntervalDays,
        p.IntervalRunHours, p.LeadDays, p.ChecklistJson, p.LastDoneAtUtc, p.NextDueAtUtc, p.IsActive);

    internal static MaintenanceOrderDto Map(MaintenanceOrder o) => new(o.Id, o.OrderNo, o.AssetId, o.StationIdSnapshot, o.PlanId, o.Type.ToString(),
        o.Status.ToString(), o.Priority, o.DueAtUtc, o.RequestedAtUtc, o.RequestedByUserId, o.AssignedToUserId, o.StartedAtUtc, o.CompletedAtUtc,
        o.Findings, o.ActionTaken, o.StateEventId, o.AiSignalId);
}
