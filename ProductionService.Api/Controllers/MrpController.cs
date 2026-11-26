using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;

namespace ProductionService.Api.Controllers;

[ApiController]
[Route("api/mrp")]
public class MrpController : ControllerBase
{
    private readonly MrpService _service;

    public MrpController(MrpService service) => _service = service;

    /// <summary>Chạy 1 lần tính MRP cho danh sách demand (Part + số lượng + hạn giao).</summary>
    [HttpPost("runs")]
    [Authorize]
    public async Task<IActionResult> RunAsync([FromBody] RunMrpRequestDto request, CancellationToken ct)
    {
        var userId = User.FindFirst("uid")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var (run, error) = await _service.RunAsync(request, userId, ct);
        if (run is not null) return Ok(run);
        return error is not null && error.Contains("Block")
            ? UnprocessableEntity(new { message = error })
            : BadRequest(new { message = error ?? "Invalid request." });
    }

    [HttpGet("runs")]
    [Authorize]
    public async Task<IActionResult> GetRunsAsync([FromQuery] int limit = 20, CancellationToken ct = default)
        => Ok(await _service.GetRunsAsync(limit, ct));

    [HttpGet("runs/{id}")]
    [Authorize]
    public async Task<IActionResult> GetRunAsync(string id, CancellationToken ct)
    {
        var dto = await _service.GetRunAsync(id, ct);
        return dto is null ? NotFound() : Ok(dto);
    }

    [HttpGet("runs/{id}/suggestions")]
    [Authorize]
    public async Task<IActionResult> GetSuggestionsAsync(string id, CancellationToken ct)
    {
        var dto = await _service.GetRunAsync(id, ct);
        return dto is null ? NotFound() : Ok(dto.Suggestions);
    }

    /// <summary>Duyệt đề xuất — Make sẽ tạo Work Order (Planned).</summary>
    [HttpPost("suggestions/{id}/approve")]
    [Authorize]
    public async Task<IActionResult> ApproveAsync(string id, CancellationToken ct)
    {
        var dto = await _service.ApproveSuggestionAsync(id, ct);
        return dto is null ? NotFound(new { message = "Not found or not in Open status." }) : Ok(dto);
    }

    [HttpPost("suggestions/{id}/reject")]
    [Authorize]
    public async Task<IActionResult> RejectAsync(string id, [FromBody] RejectSuggestionRequest? request, CancellationToken ct)
    {
        var dto = await _service.RejectSuggestionAsync(id, request?.Note, ct);
        return dto is null ? NotFound(new { message = "Not found or not in Open status." }) : Ok(dto);
    }

    public sealed class RejectSuggestionRequest
    {
        public string? Note { get; set; }
    }
}
