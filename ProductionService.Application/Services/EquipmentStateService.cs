using Microsoft.Extensions.Logging;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

/// <summary>Giá trị dự phòng từ cấu hình <c>Oee:*</c> khi bảng <c>oee_settings</c> chưa có dòng mặc định (R32).</summary>
public class OeeRuntimeOptions
{
    public int MinorStopThresholdSec { get; set; } = OeeSettings.DefaultMinorStopThresholdSec;
    public int FinalizeAfterHours { get; set; } = OeeSettings.DefaultFinalizeAfterHours;
}

public sealed record EquipmentStateDto(Guid Id, Guid StationId, string State, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc,
    double? DurationSec, Guid? LossReasonId, string Source, Guid? ProductionOrderId, string? Note);

public sealed record CurrentStateDto(Guid StationId, string State, DateTimeOffset Since, Guid? LossReasonId);

public sealed record ManualStateRequest(Guid StationId, EquipmentState State, DateTimeOffset StartedAtUtc, DateTimeOffset EndedAtUtc, Guid LossReasonId, string? Note);

public sealed record ManualCountRequest(Guid StationId, DateTimeOffset AtUtc, decimal TotalQty, decimal RejectQty, Guid? ProductionOrderId);

public sealed record CountBucketDto(DateTimeOffset BucketStartUtc, decimal TotalQty, decimal RejectQty);

/// <summary>R13 — sự kiện trạng thái máy (message Edge + thao tác người dùng PR11–PR17).</summary>
public class EquipmentStateService
{
    public const int MaxQueryDays = 31;

    private readonly IEquipmentStateRepository _events;
    private readonly IProductionCountRepository _counts;
    private readonly IStationDirectory _stations;
    private readonly ILossReasonDirectory _reasons;
    private readonly IRunningOrderResolver _orders;
    private readonly IOeeSettingsProvider _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<EquipmentStateService> _logger;
<<<<<<< Updated upstream

    public EquipmentStateService(IEquipmentStateRepository events, IProductionCountRepository counts, IStationDirectory stations,
        ILossReasonDirectory reasons, IRunningOrderResolver orders, IOeeSettingsProvider settings, TimeProvider time, ILogger<EquipmentStateService> logger)
    {
=======
    private readonly UnmappedMachineRegistry? _unmapped;
    private readonly IAutomaticProductionReporter? _automaticReporter;

    public EquipmentStateService(IEquipmentStateRepository events, IProductionCountRepository counts, IStationDirectory stations,
        ILossReasonDirectory reasons, IRunningOrderResolver orders, IOeeSettingsProvider settings, TimeProvider time, ILogger<EquipmentStateService> logger,
        UnmappedMachineRegistry? unmapped = null, IAutomaticProductionReporter? automaticReporter = null)
    {
        _automaticReporter = automaticReporter;
        _unmapped = unmapped;
>>>>>>> Stashed changes
        _events = events;
        _counts = counts;
        _stations = stations;
        _reasons = reasons;
        _orders = orders;
        _settings = settings;
        _time = time;
        _logger = logger;
    }

    /// <summary>Số message bỏ qua vì mã máy chưa ánh xạ (metric unmapped_machine_total).</summary>
    public static long UnmappedMachineTotal;

    // ── Message từ Edge ────────────────────────────────────────────────

    public async Task<bool> HandleStateChangedAsync(string machineCode, string state, DateTimeOffset changedAtUtc, Guid messageId, CancellationToken ct = default)
    {
        if (!Enum.TryParse<EquipmentState>(state, true, out var parsed) || parsed is EquipmentState.PlannedStop or EquipmentState.Offline)
        {
            _logger.LogWarning("[R13] Bỏ qua trạng thái không hợp lệ {State} của {Machine}", state, machineCode);
            return false;
        }
        var stationId = await ResolveStationAsync(machineCode, ct);
        if (stationId is null) return false;

        await ApplyAsync(stationId.Value, parsed, changedAtUtc, messageId, ct);
        return true;
    }

    public async Task<bool> HandleCountAsync(string machineCode, DateTimeOffset bucketStartUtc, double totalDelta, double rejectDelta, Guid messageId, CancellationToken ct = default)
    {
        var stationId = await ResolveStationAsync(machineCode, ct);
        if (stationId is null) return false;
        var orderId = await _orders.ResolveAsync(stationId.Value, bucketStartUtc, ct);
        var reject = Math.Min(Math.Max(0, rejectDelta), Math.Max(0, totalDelta));
<<<<<<< Updated upstream
        return await _counts.AddAsync(stationId.Value, bucketStartUtc, (decimal)Math.Max(0, totalDelta), (decimal)reject,
            ProductionCountSource.Auto, orderId, messageId, ct);
=======
        var total = (decimal)Math.Max(0, totalDelta);
        var rejected = (decimal)reject;
        var added = await _counts.AddAsync(stationId.Value, bucketStartUtc, total, rejected,
            ProductionCountSource.Auto, run?.ProductionOrderId, run?.OperationId, messageId, ct);

        // Gọi cả khi count là bản tin phát lại: khóa idempotent của báo cáo giúp phục hồi trường hợp
        // service dừng sau khi đã lưu count nhưng trước khi kịp tạo production_report.
        if (run is not null && _automaticReporter is not null)
            await _automaticReporter.TryReportAsync(machineCode, stationId.Value, run, total, rejected, messageId, bucketStartUtc, ct);
        return added;
>>>>>>> Stashed changes
    }

    /// <summary>Quy tắc 4: mở Offline (lý do OFFLINE) tại thời điểm mất kết nối.</summary>
    public async Task MarkOfflineAsync(string machineCode, DateTimeOffset sinceUtc, CancellationToken ct = default)
    {
        var stationId = await ResolveStationAsync(machineCode, ct);
        if (stationId is not null) await ApplyAsync(stationId.Value, EquipmentState.Offline, sinceUtc, null, ct);
    }

    /// <summary>Kết nối lại: đóng Offline đang mở, trả về trạng thái trước Offline (Edge không phát lại nếu trạng thái không đổi).</summary>
    public async Task MarkReconnectedAsync(string machineCode, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        var stationId = await ResolveStationAsync(machineCode, ct);
        if (stationId is null) return;
        var events = await _events.GetFromAsync(stationId.Value, atUtc.AddDays(-1), ct);
        var open = events.FirstOrDefault(e => e.IsOpen);
        if (open?.State != EquipmentState.Offline) return;
        var previous = events.Where(e => e.EndedAtUtc == open.StartedAtUtc).Select(e => (EquipmentState?)e.State).FirstOrDefault() ?? EquipmentState.Idle;
        await ApplyAsync(stationId.Value, previous, atUtc, null, ct, events);
    }

    private async Task ApplyAsync(Guid stationId, EquipmentState state, DateTimeOffset at, Guid? messageId, CancellationToken ct,
        List<EquipmentStateEvent>? loaded = null)
    {
        var events = loaded ?? await _events.GetFromAsync(stationId, at.AddDays(-1), ct);
        var orderId = await _orders.ResolveAsync(stationId, at, ct);
        var settings = await _settings.GetEffectiveAsync(stationId, ct); // R32: ngưỡng theo máy
        var change = EquipmentTimeline.ApplyStateChange(events, stationId, state, at, messageId, EquipmentEventSource.Auto,
            settings.MinorStopThresholdSec, _time.GetUtcNow(), orderId);
        if (!change.IsEmpty) await _events.SaveAsync(change.Added, ct);
    }

    private async Task<Guid?> ResolveStationAsync(string machineCode, CancellationToken ct)
    {
        var id = string.IsNullOrWhiteSpace(machineCode) ? null : await _stations.ResolveByEdgeCodeAsync(machineCode, ct);
        if (id is null)
        {
            Interlocked.Increment(ref UnmappedMachineTotal);
            _logger.LogWarning("[R13] Máy {Machine} chưa ánh xạ stations.edge_machine_code — bỏ qua message", machineCode);
        }
        return id;
    }

    // ── PR11–PR17 ──────────────────────────────────────────────────────

    public async Task<IReadOnlyList<EquipmentStateDto>> QueryAsync(Guid? stationId, DateTimeOffset from, DateTimeOffset to, EquipmentState? state, bool unassignedOnly, CancellationToken ct = default)
    {
        EnsureRange(from, to);
        return (await _events.QueryAsync(stationId, from, to, state, unassignedOnly, ct)).Select(Map).ToList();
    }

    public async Task<IReadOnlyList<CurrentStateDto>> CurrentAsync(IReadOnlyCollection<Guid>? stationIds, CancellationToken ct = default)
        => (await _events.GetOpenAsync(stationIds, ct)).Select(e => new CurrentStateDto(e.StationId, e.State.ToString(), e.StartedAtUtc, e.LossReasonId)).ToList();

    /// <summary>PR13 — gán lý do; kiểm nhóm tổn thất theo trạng thái và khóa sau khi ca finalize (trừ Oee.Config).</summary>
    public async Task<EquipmentStateDto?> AssignReasonAsync(Guid id, Guid lossReasonId, string? note, string? userId, bool canEditFinalized, CancellationToken ct = default)
    {
        var e = await _events.GetAsync(id, ct);
        if (e is null) return null;
        if (!canEditFinalized && EquipmentTimeline.IsFinalized(e, _time.GetUtcNow(), (await _settings.GetEffectiveAsync(e.StationId, ct)).FinalizeAfterHours))
            throw new ProductionRuleException(ProductionErrorCodes.EventFinalized, "Shift is finalized.");

        var reason = await _reasons.GetAsync(lossReasonId, ct) ?? throw new KeyNotFoundException($"Loss reason '{lossReasonId}' not found.");
        if (!EquipmentTimeline.IsCategoryAllowed(e.State, reason.Category))
            throw new ProductionRuleException(ProductionErrorCodes.ReasonCategoryNotAllowed, $"Category {reason.Category} is not allowed for state {e.State}.");

        e.LossReasonId = lossReasonId;
        e.Note = note is { Length: > 500 } ? note[..500] : note;
        e.ReasonAssignedByUserId = userId;
        e.ReasonAssignedAtUtc = _time.GetUtcNow();
        await _events.SaveAsync(Array.Empty<EquipmentStateEvent>(), ct);
        return Map(e);
    }

    public async Task<IReadOnlyList<EquipmentStateDto>?> SplitAsync(Guid id, DateTimeOffset at, bool canEditFinalized, CancellationToken ct = default)
    {
        var e = await _events.GetAsync(id, ct);
        if (e is null) return null;
        if (!canEditFinalized && EquipmentTimeline.IsFinalized(e, _time.GetUtcNow(), (await _settings.GetEffectiveAsync(e.StationId, ct)).FinalizeAfterHours))
            throw new ProductionRuleException(ProductionErrorCodes.EventFinalized, "Shift is finalized.");
        var second = EquipmentTimeline.Split(e, at, _time.GetUtcNow());
        await _events.SaveAsync(new[] { second }, ct);
        return new[] { Map(e), Map(second) };
    }

    public async Task<EquipmentStateDto> CreateManualAsync(ManualStateRequest r, string? userId, CancellationToken ct = default)
    {
        if (r.EndedAtUtc <= r.StartedAtUtc) throw new ProductionRuleException(ProductionErrorCodes.InvalidRange, "EndedAtUtc must be after StartedAtUtc.");
        var reason = await _reasons.GetAsync(r.LossReasonId, ct) ?? throw new KeyNotFoundException($"Loss reason '{r.LossReasonId}' not found.");
        if (!reason.IsManualEntryAllowed) throw new ProductionRuleException(ProductionErrorCodes.ReasonNotManual, "Reason does not allow manual entry.");
        if (!EquipmentTimeline.IsCategoryAllowed(r.State, reason.Category))
            throw new ProductionRuleException(ProductionErrorCodes.ReasonCategoryNotAllowed, $"Category {reason.Category} is not allowed for state {r.State}.");

        var existing = await _events.GetFromAsync(r.StationId, r.StartedAtUtc, ct);
        if (EquipmentTimeline.OverlapsAuto(existing, r.StartedAtUtc, r.EndedAtUtc))
            throw new ProductionRuleException(ProductionErrorCodes.OverlapAutoEvent, "Manual event overlaps automatic events.");

        var now = _time.GetUtcNow();
        var e = new EquipmentStateEvent
        {
            Id = Guid.NewGuid(), StationId = r.StationId, State = r.State, StartedAtUtc = r.StartedAtUtc, EndedAtUtc = r.EndedAtUtc,
            LossReasonId = r.LossReasonId, Source = EquipmentEventSource.Manual, Note = r.Note,
            ProductionOrderId = await _orders.ResolveAsync(r.StationId, r.StartedAtUtc, ct),
            ReasonAssignedByUserId = userId, ReasonAssignedAtUtc = now, CreatedAtUtc = now
        };
        await _events.SaveAsync(new[] { e }, ct);
        return Map(e);
    }

    public async Task AddManualCountAsync(ManualCountRequest r, CancellationToken ct = default)
    {
        if (r.TotalQty < 0 || r.RejectQty < 0) throw new ProductionRuleException(ProductionErrorCodes.InvalidRange, "Quantities must be >= 0.");
        if (r.RejectQty > r.TotalQty) throw new ProductionRuleException(ProductionErrorCodes.RejectGreaterThanTotal, "RejectQty must be <= TotalQty.");
        var bucket = new DateTimeOffset(r.AtUtc.UtcTicks - r.AtUtc.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
        await _counts.AddAsync(r.StationId, bucket, r.TotalQty, r.RejectQty, ProductionCountSource.Manual,
            r.ProductionOrderId ?? await _orders.ResolveAsync(r.StationId, r.AtUtc, ct), null, ct);
    }

    /// <summary>PR17 — gộp theo Minute/Hour (Shift cần lịch ca — R16).</summary>
    public async Task<IReadOnlyList<CountBucketDto>> CountsAsync(Guid stationId, DateTimeOffset from, DateTimeOffset to, string bucket, CancellationToken ct = default)
    {
        EnsureRange(from, to);
        var rows = await _counts.QueryAsync(stationId, from, to, ct);
        var size = bucket.Equals("Hour", StringComparison.OrdinalIgnoreCase) ? TimeSpan.TicksPerHour : TimeSpan.TicksPerMinute;
        return rows.GroupBy(r => r.BucketStartUtc.UtcTicks - r.BucketStartUtc.UtcTicks % size)
            .OrderBy(g => g.Key)
            .Select(g => new CountBucketDto(new DateTimeOffset(g.Key, TimeSpan.Zero), g.Sum(x => x.TotalQty), g.Sum(x => x.RejectQty)))
            .ToList();
    }

    private static void EnsureRange(DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from || (to - from).TotalDays > MaxQueryDays)
            throw new ProductionRuleException(ProductionErrorCodes.InvalidRange, $"Range must be 0..{MaxQueryDays} days.", 400);
    }

    public static EquipmentStateDto Map(EquipmentStateEvent e) => new(e.Id, e.StationId, e.State.ToString(), e.StartedAtUtc, e.EndedAtUtc,
        e.DurationSec, e.LossReasonId, e.Source.ToString(), e.ProductionOrderId, e.Note);
}
