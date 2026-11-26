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

/// <summary>R20a — GS1–GS4: hồ sơ máy sản xuất.</summary>
[ApiController]
[Route("api/assets")]
public class AssetsController : ControllerBase
{
    private readonly EquipmentAssetService _service;

    public AssetsController(EquipmentAssetService service) => _service = service;

    private string? UserId => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
    private string? UserName => User.FindFirstValue("name") ?? User.Identity?.Name;

    /// <summary>GS1.</summary>
    [HttpGet]
    [Authorize(Policy = ProductionPermissions.AssetsRead)]
    public async Task<IActionResult> Query([FromQuery] Guid? stationId, [FromQuery] AssetStatus? status, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => Ok(await _service.QueryAsync(new AssetQuery(stationId, status, search, page, pageSize), ct));

    [HttpGet("{id:guid}")]
    [Authorize(Policy = ProductionPermissions.AssetsRead)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        => await _service.GetAsync(id, ct) is { } dto ? Ok(dto) : NotFound();

    /// <summary>GS2 — lịch sử thay đổi (snapshot).</summary>
    [HttpGet("{id:guid}/history")]
    [Authorize(Policy = ProductionPermissions.AssetsRead)]
    public async Task<IActionResult> History(Guid id, CancellationToken ct) => Ok(await _service.GetHistoryAsync(id, ct));

    [HttpPost]
    [Authorize(Policy = ProductionPermissions.AssetsManage)]
    public async Task<IActionResult> Create([FromBody] UpsertAssetRequest request, CancellationToken ct)
    {
        var dto = await _service.CreateAsync(request, UserId, UserName, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = ProductionPermissions.AssetsManage)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpsertAssetRequest request, CancellationToken ct)
        => await _service.UpdateAsync(id, request, UserId, UserName, ct) is { } dto ? Ok(dto) : NotFound();

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = ProductionPermissions.AssetsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        => await _service.DeleteAsync(id, ct) ? NoContent() : NotFound();

    /// <summary>GS3 — nhập từ file .xlsx (sheet mặc định "MAY EP NHUA").</summary>
    [HttpPost("import")]
    [Authorize(Policy = ProductionPermissions.AssetsManage)]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IActionResult> Import(IFormFile file, [FromQuery] string? sheet, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { code = "FILE_REQUIRED", message = "Cần chọn file .xlsx." });
        await using var stream = file.OpenReadStream();
        return Ok(await _service.ImportAsync(stream, sheet, UserId, UserName, ct));
    }

    /// <summary>GS3 — xuất danh sách tài sản.</summary>
    [HttpPost("export")]
    [Authorize(Policy = ProductionPermissions.AssetsRead)]
    public async Task<IActionResult> Export([FromQuery] Guid? stationId, [FromQuery] AssetStatus? status, [FromQuery] string? search, CancellationToken ct)
        => File(await _service.ExportAsync(new AssetQuery(stationId, status, search), ct),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"assets-{DateTime.UtcNow:yyyyMMdd}.xlsx");

    /// <summary>GS4 — tài sản đang gắn với station (dịch vụ nội bộ: ProductionService, AI).</summary>
    [HttpGet("internal/by-station/{stationId:guid}")]
    [Authorize(Policy = "InternalService")]
    public async Task<IActionResult> ByStation(Guid stationId, CancellationToken ct)
        => await _service.GetByStationAsync(stationId, ct) is { } dto ? Ok(dto) : NotFound();
}
