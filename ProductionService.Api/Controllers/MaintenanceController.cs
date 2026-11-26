using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Application.DTOs.Maintenance;
using ProductionService.Application.Services.Maintenance;
using ProductionService.Domain.Entities;
using ProductionService.Api.Security;

namespace ProductionService.Api.Controllers;

/// <summary>R20b–c — GS5–GS10, GS12: kế hoạch, lệnh bảo trì, lịch chung, MTBF/MTTR.</summary>
[ApiController]
[Route("api/maintenance")]
public class MaintenanceController : ControllerBase
{
    private readonly MaintenanceService _service;

    public MaintenanceController(MaintenanceService service) => _service = service;

    private string? UserId => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

    // ── GS5 ──
    [HttpGet("plans")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Plans([FromQuery] Guid? assetId, [FromQuery] bool activeOnly = false, CancellationToken ct = default)
        => Ok(await _service.QueryPlansAsync(assetId, activeOnly, ct));

    [HttpGet("plans/{id:guid}")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Plan(Guid id, CancellationToken ct)
        => await _service.GetPlanAsync(id, ct) is { } dto ? Ok(dto) : NotFound();

    [HttpPost("plans")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> CreatePlan([FromBody] UpsertPlanRequest request, CancellationToken ct)
    {
        var dto = await _service.CreatePlanAsync(request, ct);
        return CreatedAtAction(nameof(Plan), new { id = dto.Id }, dto);
    }

    [HttpPut("plans/{id:guid}")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> UpdatePlan(Guid id, [FromBody] UpsertPlanRequest request, CancellationToken ct)
        => await _service.UpdatePlanAsync(id, request, ct) is { } dto ? Ok(dto) : NotFound();

    [HttpDelete("plans/{id:guid}")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> DeletePlan(Guid id, CancellationToken ct)
        => await _service.DeletePlanAsync(id, ct) ? NoContent() : NotFound();

    // ── GS6–GS8 ──
    [HttpGet("orders")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Orders([FromQuery] Guid? assetId, [FromQuery] Guid? stationId, [FromQuery] MaintenanceOrderStatus? status,
        [FromQuery] MaintenanceOrderType? type, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct = default)
        => Ok(await _service.QueryOrdersAsync(new OrderQuery(assetId, stationId, status, type, from, to), ct));

    [HttpGet("orders/{id:guid}")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Order(Guid id, CancellationToken ct)
        => await _service.GetOrderAsync(id, ct) is { } dto ? Ok(dto) : NotFound();

    [HttpPost("orders")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> CreateOrder([FromBody] CreateOrderRequest request, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await _service.CreateOrderAsync(request, UserId, ct));

    /// <summary>GS9 — ProductionService (PR35) chuyển tín hiệu AI thành lệnh bảo trì.</summary>
    [HttpPost("orders/internal")]
    [Authorize(Policy = "InternalService")]
    public async Task<IActionResult> CreateInternalOrder([FromBody] InternalOrderRequest request, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await _service.CreateInternalOrderAsync(request, ct));

    [HttpPost("orders/{id:guid}/start")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> StartOrder(Guid id, CancellationToken ct)
        => await _service.StartOrderAsync(id, ct) is { } dto ? Ok(dto) : NotFound();

    [HttpPost("orders/{id:guid}/complete")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> CompleteOrder(Guid id, [FromBody] CompleteOrderRequest request, CancellationToken ct)
        => await _service.CompleteOrderAsync(id, request, ct) is { } dto ? Ok(dto) : NotFound();

    [HttpPost("orders/{id:guid}/cancel")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> CancelOrder(Guid id, CancellationToken ct)
        => await _service.CancelOrderAsync(id, ct) is { } dto ? Ok(dto) : NotFound();

    /// <summary>GS10 — lịch năm: mốc bảo trì máy + mốc hiệu chuẩn dụng cụ đo.</summary>
    [HttpGet("calendar")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Calendar([FromQuery] int year, [FromQuery] Guid? assetId, [FromQuery] bool includeCalibrations = true,
        CancellationToken ct = default)
        => Ok(await _service.CalendarAsync(year == 0 ? DateTime.UtcNow.Year : year, assetId, includeCalibrations, ct));

    /// <summary>GS12 — MTBF/MTTR (503 khi ProductionService tắt).</summary>
    [HttpGet("reliability")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Reliability([FromQuery] Guid? assetId, [FromQuery] Guid? stationId, [FromQuery] DateTimeOffset from,
        [FromQuery] DateTimeOffset to, CancellationToken ct)
        => await _service.ReliabilityAsync(assetId, stationId, from, to, ct) is { } dto ? Ok(dto) : NotFound();
}

/// <summary>GS11 — báo cáo bảo trì (JSON hoặc .xlsx).</summary>
[ApiController]
[Route("api/reports")]
public class MaintenanceReportsController : ControllerBase
{
    private readonly MaintenanceService _service;

    public MaintenanceReportsController(MaintenanceService service) => _service = service;

    [HttpGet("maintenance")]
    [Authorize(Policy = ProductionPermissions.MaintenanceRead)]
    public async Task<IActionResult> Maintenance([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, [FromQuery] string groupBy = "Asset",
        [FromQuery] string format = "json", CancellationToken ct = default)
    {
        if (format.Equals("xlsx", StringComparison.OrdinalIgnoreCase))
            return File(await _service.ReportXlsxAsync(from, to, groupBy, ct),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"maintenance-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx");

        var (headers, rows) = await _service.ReportAsync(from, to, groupBy, ct);
        return Ok(new { from, to, groupBy, columns = headers, rows });
    }
}
