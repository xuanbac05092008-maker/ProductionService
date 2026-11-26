using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;

namespace ProductionService.Api.Controllers;

/// <summary>R13 — PR11–PR15: sự kiện trạng thái máy.</summary>
[ApiController]
[Route("api/equipment-states")]
public class EquipmentStatesController : ControllerBase
{
    private readonly EquipmentStateService _service;
    private readonly IdempotencyService _idempotency;

    public EquipmentStatesController(EquipmentStateService service, IdempotencyService idempotency)
    {
        _service = service;
        _idempotency = idempotency;
    }

    private string? UserId => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

    /// <summary>PR11 — quyền Equipment.State.Read hoặc khóa nội bộ (ProductionService tính MTBF/MTTR).</summary>
    [HttpGet]
    [Authorize(Policy = ProductionPermissions.EquipmentStateReadOrInternal)]
    public async Task<IActionResult> Query([FromQuery] Guid? stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        [FromQuery] EquipmentState? state, [FromQuery] bool unassignedOnly, CancellationToken ct)
        => Ok(await _service.QueryAsync(stationId, from, to, state, unassignedOnly, ct));

    /// <summary>PR12 — <c>stationIds</c> phân tách bằng dấu phẩy; bỏ trống = mọi máy.</summary>
    [HttpGet("current")]
    [Authorize(Policy = ProductionPermissions.EquipmentStateRead)]
    public async Task<IActionResult> Current([FromQuery] string? stationIds, CancellationToken ct)
    {
        var ids = stationIds?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
        return Ok(await _service.CurrentAsync(ids is { Count: > 0 } ? ids : null, ct));
    }

    public sealed record AssignReasonRequest(Guid LossReasonId, string? Note);

    /// <summary>PR13 — sửa lý do; ca đã finalize chỉ người có Oee.Config. Header tùy chọn <c>Idempotency-Key</c> (R15).</summary>
    [HttpPut("{id:guid}/reason")]
    [Authorize(Policy = ProductionPermissions.EquipmentStateManage)]
    public async Task<IActionResult> AssignReason(Guid id, [FromBody] AssignReasonRequest request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey, CancellationToken ct)
    {
        if (idempotencyKey is { } key && await _idempotency.FindAsync(key, "PR13", ct) is { } hit) return Idempotent.Replay(hit, StatusCodes.Status200OK);
        var canEditFinal = await PermissionHandler.HasPermissionAsync(HttpContext, ProductionPermissions.OeeConfig);
        var dto = await _service.AssignReasonAsync(id, request.LossReasonId, request.Note, UserId, canEditFinal, ct);
        if (dto is null) return NotFound();
        if (idempotencyKey is { } k) await _idempotency.SaveAsync(k, "PR13", dto, ct);
        return Ok(dto);
    }

    public sealed record SplitRequest(DateTimeOffset AtUtc);

    /// <summary>PR14.</summary>
    [HttpPost("{id:guid}/split")]
    [Authorize(Policy = ProductionPermissions.EquipmentStateManage)]
    public async Task<IActionResult> Split(Guid id, [FromBody] SplitRequest request, CancellationToken ct)
    {
        var canEditFinal = await PermissionHandler.HasPermissionAsync(HttpContext, ProductionPermissions.OeeConfig);
        return await _service.SplitAsync(id, request.AtUtc, canEditFinal, ct) is { } dto ? Ok(dto) : NotFound();
    }

    /// <summary>PR15 — sự kiện nhập tay (máy chưa có Edge).</summary>
    [HttpPost("manual")]
    [Authorize(Policy = ProductionPermissions.EquipmentStateManage)]
    public async Task<IActionResult> Manual([FromBody] ManualStateRequest request, [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey,
        CancellationToken ct)
    {
        if (idempotencyKey is { } key && await _idempotency.FindAsync(key, "PR15", ct) is { } hit) return Idempotent.Replay(hit, StatusCodes.Status201Created);
        var dto = await _service.CreateManualAsync(request, UserId, ct);
        if (idempotencyKey is { } k) await _idempotency.SaveAsync(k, "PR15", dto, ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }
}

/// <summary>R13 — PR16, PR17: sản lượng.</summary>
[ApiController]
[Route("api/production-counts")]
public class ProductionCountsController : ControllerBase
{
    private readonly EquipmentStateService _service;
    private readonly IdempotencyService _idempotency;

    public ProductionCountsController(EquipmentStateService service, IdempotencyService idempotency)
    {
        _service = service;
        _idempotency = idempotency;
    }

    /// <summary>PR16 — header tùy chọn <c>Idempotency-Key</c> (R15).</summary>
    [HttpPost("manual")]
    [Authorize(Policy = ProductionPermissions.ProductionReport)]
    public async Task<IActionResult> Manual([FromBody] ManualCountRequest request, [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey,
        CancellationToken ct)
    {
        if (idempotencyKey is { } key && await _idempotency.FindAsync(key, "PR16", ct) is not null) return StatusCode(StatusCodes.Status201Created);
        await _service.AddManualCountAsync(request, ct);
        if (idempotencyKey is { } k) await _idempotency.SaveAsync(k, "PR16", null, ct);
        return StatusCode(StatusCodes.Status201Created);
    }

    [HttpGet]
    [Authorize(Policy = ProductionPermissions.EquipmentStateRead)]
    public async Task<IActionResult> Query([FromQuery] Guid stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        [FromQuery] string bucket = "Minute", CancellationToken ct = default)
        => Ok(await _service.CountsAsync(stationId, from, to, bucket, ct));
}
