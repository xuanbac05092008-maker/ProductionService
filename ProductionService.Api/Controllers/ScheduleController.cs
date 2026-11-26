using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;

namespace ProductionService.Api.Controllers;

[ApiController]
[Route("api")]
public class ScheduleController : ControllerBase
{
    private readonly ScheduleService _service;

    public ScheduleController(ScheduleService service) => _service = service;

    /// <summary>Lịch trình theo trạm/khoảng thời gian (dữ liệu cho Gantt view).</summary>
    [HttpGet("schedule")]
    [Authorize]
    public async Task<IActionResult> GetScheduleAsync(
        [FromQuery] string stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
        => Ok(await _service.GetByStationAsync(stationId, from, to, ct));

    /// <summary>Gán khung giờ máy/nhân lực cho một Work Order.</summary>
    [HttpPost("schedule/slots")]
    [Authorize]
    public async Task<IActionResult> CreateSlotAsync([FromBody] CreateScheduleSlotRequestDto request, CancellationToken ct)
    {
        var (slot, error) = await _service.CreateSlotAsync(request, ct);
        return slot is null ? UnprocessableEntity(new { message = error }) : Ok(slot);
    }

    [HttpDelete("schedule/slots/{id}")]
    [Authorize]
    public async Task<IActionResult> DeleteSlotAsync(string id, CancellationToken ct)
        => await _service.DeleteSlotAsync(id, ct) ? NoContent() : NotFound();

    /// <summary>R44 — dữ liệu Gantt mọi trạm trong khoảng thời gian (thanh theo khung giờ đã đặt).</summary>
    [HttpGet("schedule/gantt")]
    [Authorize]
    public async Task<IActionResult> GetGanttAsync([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
        => to <= from
            ? BadRequest(new { message = "Invalid time range." })
            : Ok(await _service.GetGanttAsync(from, to, ct));

    /// <summary>
    /// R44 — lập lịch hữu hạn năng lực theo ca (mặc định mô phỏng; <c>apply=true</c> ghi khung giờ).
    /// Lệnh không xếp được trả kèm lý do (NO_ROUTING, NO_CAPACITY:n...).
    /// </summary>
    [HttpPost("schedule/auto")]
    [Authorize]
    public async Task<IActionResult> AutoScheduleAsync([FromBody] AutoScheduleRequestDto request, CancellationToken ct)
        => Ok(await _service.AutoScheduleAsync(request, ct));

    /// <summary>Công suất khả dụng của trạm trong khoảng thời gian (theo khung ca CF9 khi có).</summary>
    [HttpGet("capacity")]
    [Authorize]
    public async Task<IActionResult> GetCapacityAsync(
        [FromQuery] string stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
    {
        var dto = await _service.GetCapacityAsync(stationId, from, to, ct);
        return dto is null ? BadRequest(new { message = "Invalid stationId or time range." }) : Ok(dto);
    }
}
