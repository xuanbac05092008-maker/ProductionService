using System.Text.Json;
using ProductionService.Application.DTOs;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

public sealed record TerminalStationDto(Guid Id, string? Code, string Name);
public sealed record TerminalStateDto(string State, DateTimeOffset StartedAtUtc, Guid? LossReasonId);
public sealed record TerminalWorkOrderDto(Guid Id, string OrderNo, Guid PartId, decimal Quantity, decimal GoodQty, decimal ScrapQty);
public sealed record TerminalShiftDto(Guid ShiftConfigId, string? ShiftCode, DateTimeOffset StartUtc, DateTimeOffset EndUtc);
public sealed record TerminalCountsDto(decimal Produced, decimal Good, decimal Scrap);
public sealed record UnassignedStopDto(Guid EventId, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc, double DurationSec);

/// <summary>PR10 — ngữ cảnh màn hình vận hành tại máy.</summary>
public sealed record TerminalContextDto(TerminalStationDto Station, TerminalStateDto? CurrentState, TerminalWorkOrderDto? CurrentWorkOrder,
    OperationDto? CurrentOperation, TerminalShiftDto? Shift, TerminalCountsDto TodayCounts, IReadOnlyList<UnassignedStopDto> UnassignedStops);

/// <summary>
/// R15 — API cho màn hình vận hành (ui-operator-terminal.md): PR10 gom trạng thái máy, WO/công đoạn đang chạy, ca hiện tại,
/// sản lượng ca (cùng quy tắc PQ/GQ của OEE) và các lần dừng chưa gán lý do.
/// </summary>
public class TerminalService
{
    private readonly IOeeMasterDirectory _master;
    private readonly IEquipmentStateRepository _events;
    private readonly IRunningOrderResolver _running;
    private readonly IProductionOrderRepository _orders;
    private readonly IWorkOrderExecutionRepository _execution;
    private readonly OeeService _oee;
    private readonly TimeProvider _time;

    public TerminalService(IOeeMasterDirectory master, IEquipmentStateRepository events, IRunningOrderResolver running, IProductionOrderRepository orders,
        IWorkOrderExecutionRepository execution, OeeService oee, TimeProvider time)
    {
        _master = master;
        _events = events;
        _running = running;
        _orders = orders;
        _execution = execution;
        _oee = oee;
        _time = time;
    }

    /// <summary>null khi máy chưa khai báo ở ConfigService (404).</summary>
    public async Task<TerminalContextDto?> GetContextAsync(Guid stationId, CancellationToken ct = default)
    {
        var station = (await _master.GetStationsAsync(ct)).FirstOrDefault(s => s.Id == stationId);
        if (station is null) return null;
        var now = _time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        // Ca hiện tại (ca qua đêm thuộc ngày bắt đầu); ngoài ca → tính từ 00:00 UTC hôm nay
        var shift = (await _master.GetPlannedWindowsAsync(stationId, today.AddDays(-1), today, ct))
            .FirstOrDefault(w => w.StartUtc <= now && now < w.EndUtc);
        var window = shift ?? new ShiftWindow(Guid.Empty, null, today, new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), now,
            Array.Empty<BreakWindow>());

        var open = (await _events.GetOpenAsync(new[] { stationId }, ct)).FirstOrDefault();
        var events = await _events.QueryAsync(stationId, window.StartUtc, now, null, true, ct);
        var unassigned = events
            .Where(e => e.LossReasonId == SystemLossReasons.Unassigned)
            .OrderBy(e => e.StartedAtUtc)
            .Select(e => new UnassignedStopDto(e.Id, e.StartedAtUtc, e.EndedAtUtc, ((e.EndedAtUtc ?? now) - e.StartedAtUtc).TotalSeconds))
            .ToList();

        TerminalWorkOrderDto? wo = null;
        OperationDto? op = null;
        if (await _running.ResolveAsync(stationId, now, ct) is { } orderId && await _orders.GetByIdAsync(orderId.ToString("D"), ct) is { } order)
        {
            wo = new TerminalWorkOrderDto(order.Id, order.OrderNo, order.PartId, order.Quantity, order.GoodQty, order.ScrapQty);
            var ops = (await _execution.GetOperationsAsync(order.Id, ct)).Where(o => o.StationId == stationId || o.StationId == null).ToList();
            var current = ops.FirstOrDefault(o => o.Status == OperationStatus.InProgress)
                          ?? ops.FirstOrDefault(o => o.Status is OperationStatus.Paused or OperationStatus.Pending);
            if (current is not null)
                op = new OperationDto(current.Id, current.StepNo, current.OperationId, current.StationId, current.PlannedQty, current.GoodQty,
                    current.ScrapQty, current.ReworkQty, current.Status.ToString(), current.ActualStartUtc, current.ActualEndUtc);
        }

        var calc = (await _oee.CalculateAsync(stationId, window.Clip(window.StartUtc, now) ?? window, ct)).Result;

        return new TerminalContextDto(
            new TerminalStationDto(station.Id, station.Code, station.Name),
            open is null ? null : new TerminalStateDto(open.State.ToString(), open.StartedAtUtc, open.LossReasonId),
            wo, op,
            shift is null ? null : new TerminalShiftDto(shift.ShiftConfigId, shift.ShiftCode, shift.StartUtc, shift.EndUtc),
            new TerminalCountsDto(calc.ProducedQty, calc.GoodQty, calc.ScrapQty),
            unassigned);
    }
}

/// <summary>
/// Header <c>Idempotency-Key</c> cho PR13, PR15, PR16 (hàng đợi ngoại tuyến của terminal). Gửi lại cùng khóa trong 24 giờ
/// trả lại kết quả lần đầu. (PR7 lưu khóa trong cùng transaction — xem <see cref="WorkOrderService.ReportAsync"/>.)
/// </summary>
public class IdempotencyService
{
    private readonly IWorkOrderExecutionRepository _repository;
    private readonly TimeProvider _time;

    public IdempotencyService(IWorkOrderExecutionRepository repository, TimeProvider time)
    {
        _repository = repository;
        _time = time;
    }

    public Task<IdempotencyRecord?> FindAsync(Guid key, string endpoint, CancellationToken ct = default)
        => _repository.FindIdempotencyAsync(key, endpoint, _time.GetUtcNow() - WorkOrderRules.VoidWindow, ct);

    public Task SaveAsync(Guid key, string endpoint, object? response, CancellationToken ct = default)
        => _repository.SaveIdempotencyAsync(new IdempotencyRecord
        {
            Key = key,
            Endpoint = endpoint,
            ResponseJson = response is null ? "" : JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            CreatedAtUtc = _time.GetUtcNow()
        }, ct);
}
