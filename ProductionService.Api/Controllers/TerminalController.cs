using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;

namespace ProductionService.Api.Controllers;

/// <summary>R15 — PR10: ngữ cảnh màn hình vận hành tại máy (ui-operator-terminal.md).</summary>
[ApiController]
[Route("api/terminal")]
public class TerminalController : ControllerBase
{
    private readonly TerminalService _service;
    public TerminalController(TerminalService service) => _service = service;

    [HttpGet("stations/{stationId:guid}/context")]
    [Authorize(Policy = ProductionPermissions.EquipmentStateRead)]
    public async Task<IActionResult> Context(Guid stationId, CancellationToken ct)
        => await _service.GetContextAsync(stationId, ct) is { } dto ? Ok(dto) : NotFound(new { message = "Máy chưa được khai báo." });
}

/// <summary>Trả lại kết quả đã lưu của một yêu cầu idempotent.</summary>
internal static class Idempotent
{
    public static IActionResult Replay(IdempotencyRecord hit, int status)
        => string.IsNullOrEmpty(hit.ResponseJson)
            ? new StatusCodeResult(status)
            : new ContentResult { StatusCode = status, ContentType = "application/json", Content = hit.ResponseJson };
}
