using ProductionService.Application.DTOs;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

public class ScheduleService
{
    public const int MaxHorizonDays = 28;
    private const string AutoNotePrefix = "AUTO R44";

    private readonly IScheduleSlotRepository _slotRepository;
    private readonly IProductionOrderRepository _orderRepository;
    private readonly IRoutingClient? _routingClient;
    private readonly IOeeMasterDirectory? _master;

    public ScheduleService(
        IScheduleSlotRepository slotRepository,
        IProductionOrderRepository orderRepository,
        IRoutingClient? routingClient = null,
        IOeeMasterDirectory? master = null)
    {
        _slotRepository = slotRepository;
        _orderRepository = orderRepository;
        _routingClient = routingClient;
        _master = master;
    }

    public async Task<IReadOnlyList<ScheduleSlotDto>> GetByStationAsync(string stationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        if (!Guid.TryParse(stationId, out var g)) return new List<ScheduleSlotDto>();
        return (await _slotRepository.GetByStationAsync(g, fromUtc, toUtc, ct)).Select(Map).ToList();
    }

    /// <summary>Gán khung giờ máy — từ chối khi trùng lịch trạm.</summary>
    public async Task<(ScheduleSlotDto? slot, string? error)> CreateSlotAsync(CreateScheduleSlotRequestDto request, CancellationToken ct = default)
    {
        if (!Guid.TryParse(request.ProductionOrderId, out var orderId)) return (null, "Invalid ProductionOrderId.");
        if (!Guid.TryParse(request.StationId, out var stationId)) return (null, "Invalid StationId.");
        if (request.EndUtc <= request.StartUtc) return (null, "EndUtc must be after StartUtc.");

        var order = await _orderRepository.GetByIdAsync(request.ProductionOrderId, ct);
        if (order is null) return (null, "Production order not found.");
        if (IsFinished(order)) return (null, "Cannot schedule a finished/cancelled order.");

        if (await _slotRepository.HasOverlapAsync(stationId, request.StartUtc, request.EndUtc, null, ct))
            return (null, "Slot overlaps an existing booking on this station.");

        var slot = new ScheduleSlot
        {
            ProductionOrderId = orderId,
            StationId = stationId,
            StartUtc = request.StartUtc,
            EndUtc = request.EndUtc,
            AssignedUserId = string.IsNullOrWhiteSpace(request.AssignedUserId) ? null : request.AssignedUserId.Trim(),
            Note = request.Note
        };
        await _slotRepository.CreateAsync(slot, ct);
        return (Map(slot), null);
    }

    public Task<bool> DeleteSlotAsync(string id, CancellationToken ct = default) => _slotRepository.DeleteAsync(id, ct);

    /// <summary>
    /// Công suất khả dụng: tổng giờ theo khung ca CF9 (trừ nghỉ có kế hoạch) − giờ đã đặt trong ca.
    /// Khi chưa khai báo ca hoặc khoảng &gt; 28 ngày: dùng giờ lịch thô như trước.
    /// </summary>
    public async Task<CapacityDto?> GetCapacityAsync(string stationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        if (!Guid.TryParse(stationId, out var g) || toUtc <= fromUtc) return null;

        var slots = await _slotRepository.GetByStationAsync(g, fromUtc, toUtc, ct);
        var working = await GetWorkingIntervalsAsync(g, fromUtc, toUtc, ct);
        var shiftBased = working.Count > 0;
        var capacity = shiftBased ? working : new[] { new TimeInterval(fromUtc, toUtc) };

        var total = capacity.Sum(i => i.Minutes) / 60d;
        var free = FiniteCapacityScheduler.Subtract(capacity, slots.Select(s => new TimeInterval(s.StartUtc, s.EndUtc)));
        var available = free.Sum(i => i.Minutes) / 60d;

        return new CapacityDto
        {
            StationId = stationId,
            FromUtc = fromUtc,
            ToUtc = toUtc,
            TotalHours = Math.Round(total, 2),
            BookedHours = Math.Round(total - available, 2),
            AvailableHours = Math.Round(available, 2),
            ShiftBased = shiftBased,
            Slots = slots.Select(Map).ToList()
        };
    }

    /// <summary>Gantt: mọi khung giờ trong khoảng, kèm số lệnh và cờ trễ hạn.</summary>
    public async Task<IReadOnlyList<GanttBarDto>> GetGanttAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        if (toUtc <= fromUtc) return Array.Empty<GanttBarDto>();
        var slots = await _slotRepository.GetInRangeAsync(fromUtc, toUtc, ct);
        var orders = new Dictionary<Guid, ProductionOrder?>();
        foreach (var id in slots.Select(s => s.ProductionOrderId).Distinct())
            orders[id] = await _orderRepository.GetByIdAsync(id.ToString("D"), ct);

        return slots.Select(s =>
        {
            var order = orders[s.ProductionOrderId];
            return new GanttBarDto
            {
                SlotId = s.Id.ToString("D"),
                ProductionOrderId = s.ProductionOrderId.ToString("D"),
                OrderNo = order?.OrderNo,
                StationId = s.StationId.ToString("D"),
                StartUtc = s.StartUtc,
                EndUtc = s.EndUtc,
                IsLate = order?.DueDateUtc is { } due && s.EndUtc > due,
                Note = s.Note
            };
        }).ToList();
    }

    /// <summary>
    /// R44: xếp lịch hữu hạn năng lực theo ca cho các lệnh Planned/Released/Dispatched/InProgress.
    /// Thời lượng công đoạn = setup + (SL còn lại / yield) × cycle time routing (thiếu cycle time thì dùng PRI CF14).
    /// <c>Apply=false</c> chỉ trả kết quả mô phỏng cho Gantt; <c>Apply=true</c> ghi khung giờ và PlannedStartUtc.
    /// </summary>
    public async Task<AutoScheduleResultDto> AutoScheduleAsync(AutoScheduleRequestDto request, CancellationToken ct = default)
    {
        var fromUtc = request.FromUtc ?? DateTimeOffset.UtcNow;
        var toUtc = fromUtc.AddDays(Math.Clamp(request.HorizonDays, 1, MaxHorizonDays));
        var result = new AutoScheduleResultDto { FromUtc = fromUtc, ToUtc = toUtc, Applied = request.Apply };

        var orders = await LoadCandidateOrdersAsync(request.ProductionOrderIds, ct);
        var jobs = new List<ScheduleJob>();
        var stations = new HashSet<Guid>();

        foreach (var order in orders)
        {
            if (order.RoutingId is null || _routingClient is null || !_routingClient.IsConfigured)
            {
                result.Orders.Add(Unscheduled(order, "NO_ROUTING"));
                continue;
            }
            if ((await _slotRepository.GetByProductionOrderAsync(order.Id, ct)).Count > 0)
            {
                result.Orders.Add(Unscheduled(order, "ALREADY_SCHEDULED"));
                continue;
            }

            var steps = await _routingClient.GetStepsAsync(order.RoutingId.Value, ct);
            if (steps is null)
            {
                result.Orders.Add(Unscheduled(order, "NO_ROUTING"));
                continue;
            }

            var remainingQty = Math.Max(0m, order.Quantity - order.GoodQty);
            var operations = new List<ScheduleOperation>();
            foreach (var step in steps.OrderBy(s => s.StepNo))
            {
                var cycleSec = step.CycleTimeSeconds;
                if (cycleSec <= 0 && step.StationId is { } sid && _master is not null)
                    cycleSec = await _master.GetPriSecAsync(sid, order.PartId, DateOnly.FromDateTime(fromUtc.UtcDateTime), ct) ?? 0m;
                operations.Add(new ScheduleOperation(step.StepNo, step.StationId, OperationMinutes(step, cycleSec, remainingQty)));
                if (step.StationId is { } stationId) stations.Add(stationId);
            }
            jobs.Add(new ScheduleJob(order.Id, order.OrderNo, order.Priority, order.DueDateUtc, operations));
        }

        var freeTime = new Dictionary<Guid, IReadOnlyList<TimeInterval>>();
        foreach (var stationId in stations)
        {
            var working = await GetWorkingIntervalsAsync(stationId, fromUtc, toUtc, ct);
            var booked = await _slotRepository.GetByStationAsync(stationId, fromUtc, toUtc, ct);
            freeTime[stationId] = FiniteCapacityScheduler.Subtract(working, booked.Select(b => new TimeInterval(b.StartUtc, b.EndUtc)));
        }

        var scheduled = FiniteCapacityScheduler.Schedule(jobs, freeTime, fromUtc);
        var byId = orders.ToDictionary(o => o.Id);
        foreach (var job in scheduled)
        {
            result.Orders.Add(new ScheduledOrderDto
            {
                ProductionOrderId = job.OrderId.ToString("D"),
                OrderNo = job.OrderNo,
                Priority = job.Priority,
                DueDateUtc = job.DueUtc,
                PlannedStartUtc = job.StartUtc,
                PlannedEndUtc = job.EndUtc,
                IsLate = job.IsLate,
                UnscheduledReason = job.UnscheduledReason
            });

            foreach (var segment in job.Segments)
            {
                var bar = new GanttBarDto
                {
                    ProductionOrderId = segment.OrderId.ToString("D"),
                    OrderNo = segment.OrderNo,
                    StepNo = segment.StepNo,
                    StationId = segment.StationId.ToString("D"),
                    StartUtc = segment.StartUtc,
                    EndUtc = segment.EndUtc,
                    IsLate = job.IsLate,
                    Note = $"{AutoNotePrefix} · bước {segment.StepNo}"
                };
                if (request.Apply)
                {
                    var slot = new ScheduleSlot
                    {
                        Id = Guid.NewGuid(),
                        ProductionOrderId = segment.OrderId,
                        StationId = segment.StationId,
                        StartUtc = segment.StartUtc,
                        EndUtc = segment.EndUtc,
                        Note = bar.Note
                    };
                    await _slotRepository.CreateAsync(slot, ct);
                    bar.SlotId = slot.Id.ToString("D");
                }
                result.Bars.Add(bar);
            }

            if (request.Apply && job.StartUtc.HasValue && byId.TryGetValue(job.OrderId, out var order))
            {
                order.PlannedStartUtc = job.StartUtc;
                await _orderRepository.UpdateAsync(order, ct);
            }
        }

        result.Orders = result.Orders
            .OrderBy(o => o.UnscheduledReason is null ? 0 : 1)
            .ThenBy(o => o.PlannedStartUtc)
            .ThenBy(o => o.OrderNo, StringComparer.Ordinal)
            .ToList();
        return result;
    }

    /// <summary>Phút = setup + (SL còn lại / yield%) × cycle(s) / 60.</summary>
    public static double OperationMinutes(RoutingStepInfo step, decimal cycleTimeSeconds, decimal remainingQty)
    {
        var yield = step.YieldPercent > 0 ? step.YieldPercent / 100m : 1m;
        var run = remainingQty <= 0 ? 0m : remainingQty / yield * cycleTimeSeconds / 60m;
        return (double)(step.SetupTimeMinutes + run);
    }

    private async Task<IReadOnlyList<ProductionOrder>> LoadCandidateOrdersAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        if (ids.Count > 0)
        {
            var list = new List<ProductionOrder>();
            foreach (var id in ids.Distinct())
            {
                var order = await _orderRepository.GetByIdAsync(id, ct);
                if (order is not null && !IsFinished(order)) list.Add(order);
            }
            return list;
        }

        var active = new List<ProductionOrder>();
        foreach (var status in new[] { ProductionOrderStatus.Planned, ProductionOrderStatus.Released,
                     ProductionOrderStatus.Dispatched, ProductionOrderStatus.InProgress })
            active.AddRange(await _orderRepository.GetAllAsync(status, null, null, ct));
        return active;
    }

    /// <summary>Khoảng làm việc theo ca của trạm trong [from, to); rỗng khi chưa có ca hoặc ConfigService tắt.</summary>
    private async Task<IReadOnlyList<TimeInterval>> GetWorkingIntervalsAsync(Guid stationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct)
    {
        if (_master is null || (toUtc - fromUtc).TotalDays > MaxHorizonDays) return Array.Empty<TimeInterval>();
        var windows = await _master.GetPlannedWindowsAsync(stationId,
            DateOnly.FromDateTime(fromUtc.UtcDateTime).AddDays(-1), DateOnly.FromDateTime(toUtc.UtcDateTime), ct);
        return FiniteCapacityScheduler.Clip(FiniteCapacityScheduler.FromShiftWindows(windows), fromUtc, toUtc);
    }

    private static bool IsFinished(ProductionOrder order)
        => order.Status is ProductionOrderStatus.Completed or ProductionOrderStatus.Closed or ProductionOrderStatus.Cancelled;

    private static ScheduledOrderDto Unscheduled(ProductionOrder order, string reason) => new()
    {
        ProductionOrderId = order.Id.ToString("D"),
        OrderNo = order.OrderNo,
        Priority = order.Priority,
        DueDateUtc = order.DueDateUtc,
        UnscheduledReason = reason
    };

    private static ScheduleSlotDto Map(ScheduleSlot m) => new()
    {
        Id = m.Id.ToString("D"),
        ProductionOrderId = m.ProductionOrderId.ToString("D"),
        StationId = m.StationId.ToString("D"),
        StartUtc = m.StartUtc,
        EndUtc = m.EndUtc,
        AssignedUserId = m.AssignedUserId,
        Note = m.Note
    };
}
