using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;

namespace ProductionService.Api.Controllers;

/// <summary>R31 — PR32–PR36: tín hiệu AI từ AIService (chỉ là gợi ý, người dùng quyết định).</summary>
[ApiController]
[Route("api/ai-signals")]
public class AiSignalsController : ControllerBase
{
    private readonly AiSignalService _service;
    public AiSignalsController(AiSignalService service) => _service = service;

    private string UserId => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";

    /// <summary>PR32 — chỉ service token scope <c>ai-signal-write</c>; gửi lại cùng id trả 200.</summary>
    [HttpPost]
    [Authorize(Policy = ProductionPermissions.AiSignalWriteScope)]
    public async Task<IActionResult> Receive([FromBody] AiSignalRequest request, CancellationToken ct)
    {
        var (dto, created) = await _service.ReceiveAsync(request, ct);
        return StatusCode(created ? StatusCodes.Status201Created : StatusCodes.Status200OK, dto);
    }

    /// <summary>PR33.</summary>
    [HttpGet]
    [Authorize(Policy = ProductionPermissions.AiSignalsRead)]
    public async Task<IActionResult> Query([FromQuery] Guid? stationId, [FromQuery] string? detectorCode, [FromQuery] AiSignalState? state,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct = default)
        => Ok(await _service.QueryAsync(stationId, detectorCode, state, from, to, UserId, ct));

    /// <summary>PR34 — gửi lại cùng người dùng sẽ cập nhật phản hồi cũ.</summary>
    [HttpPost("{id:guid}/feedback")]
    [Authorize(Policy = ProductionPermissions.AiSignalsFeedback)]
    public async Task<IActionResult> Feedback(Guid id, [FromBody] AiFeedbackRequest request, CancellationToken ct)
        => await _service.FeedbackAsync(id, request, UserId, ct) ? NoContent() : NotFound();

    [HttpPut("{id:guid}/feedback")]
    [Authorize(Policy = ProductionPermissions.AiSignalsFeedback)]
    public Task<IActionResult> UpdateFeedback(Guid id, [FromBody] AiFeedbackRequest request, CancellationToken ct)
        => Feedback(id, request, ct);

    /// <summary>PR35 — người dùng bấm chuyển thành lệnh bảo trì (ProductionService GS9).</summary>
    [HttpPost("{id:guid}/convert-to-maintenance")]
    [Authorize(Policy = ProductionPermissions.MaintenanceManage)]
    public async Task<IActionResult> Convert(Guid id, [FromBody] ConvertToMaintenanceRequest request, CancellationToken ct)
        => await _service.ConvertToMaintenanceAsync(id, request, ct) is { } order
            ? StatusCode(StatusCodes.Status201Created, order)
            : NotFound();

    /// <summary>PR36 — AIService kéo phản hồi (scope <c>readonly-aggregate</c> hoặc quyền AiSignals.Read).</summary>
    [HttpGet("feedback")]
    [Authorize(Policy = ProductionPermissions.AiSignalsReadOrAggregateScope)]
    public async Task<IActionResult> PullFeedback([FromQuery] DateTimeOffset? since, CancellationToken ct)
        => Ok(await _service.PullFeedbackAsync(since, ct));
}
