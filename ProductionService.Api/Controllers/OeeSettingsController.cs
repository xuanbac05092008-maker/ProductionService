using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.Services;

namespace ProductionService.Api.Controllers;

/// <summary>R32 — PR24: tham số OEE (mặc định nhà máy khi <c>stationId</c> trống, ghi đè theo máy).</summary>
[ApiController]
[Route("api/oee/settings")]
public class OeeSettingsController : ControllerBase
{
    private readonly OeeSettingsService _service;
    public OeeSettingsController(OeeSettingsService service) => _service = service;

    /// <summary><c>isDefault</c> = true khi máy chưa ghi đè (UI: "Đang dùng mặc định nhà máy").</summary>
    [HttpGet]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> Get([FromQuery] Guid? stationId, CancellationToken ct)
        => Ok(await _service.GetEffectiveAsync(stationId, ct));

    [HttpPut]
    [Authorize(Policy = ProductionPermissions.OeeConfig)]
    public async Task<IActionResult> Put([FromBody] UpdateOeeSettingsRequest request, CancellationToken ct)
        => Ok(await _service.UpdateAsync(request, User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier), ct));

    /// <summary>Bỏ ghi đè của máy (quay về mặc định nhà máy).</summary>
    [HttpDelete]
    [Authorize(Policy = ProductionPermissions.OeeConfig)]
    public async Task<IActionResult> Reset([FromQuery] Guid stationId, CancellationToken ct)
        => await _service.ResetAsync(stationId, ct) ? NoContent() : NotFound();
}
