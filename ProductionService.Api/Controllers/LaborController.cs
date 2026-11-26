using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;

namespace ProductionService.Api.Controllers;

/// <summary>Labor Management — ghi giờ công theo người × lệnh sản xuất (terminal tại máy hoặc tổ trưởng ghi thay).</summary>
[ApiController]
[Route("api/labor")]
public class LaborController : ControllerBase
{
    private readonly LaborService _service;
    private readonly IAuthorizationService _authorization;

    public LaborController(LaborService service, IAuthorizationService authorization)
    {
        _service = service;
        _authorization = authorization;
    }

    private string UserId => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";

    private async Task<bool> CanManageAsync()
        => (await _authorization.AuthorizeAsync(User, ProductionPermissions.LaborManage)).Succeeded;

    /// <summary>Bắt đầu giờ công; 409 LABOR_ALREADY_OPEN khi người này đang có giờ công mở.</summary>
    [HttpPost("clock-in")]
    [Authorize(Policy = ProductionPermissions.LaborReport)]
    public async Task<IActionResult> ClockInAsync([FromBody] ClockInRequestDto request, CancellationToken ct)
        => Ok(await _service.ClockInAsync(request, UserId, await CanManageAsync(), ct));

    [HttpPost("{id:guid}/clock-out")]
    [Authorize(Policy = ProductionPermissions.LaborReport)]
    public async Task<IActionResult> ClockOutAsync(Guid id, [FromBody] ClockOutRequestDto? request, CancellationToken ct)
    {
        var dto = await _service.ClockOutAsync(id, request ?? new ClockOutRequestDto(), UserId, await CanManageAsync(), ct);
        return dto is null ? NotFound() : Ok(dto);
    }

    /// <summary>Giờ công đang mở của người đăng nhập (204 nếu không có).</summary>
    [HttpGet("me/open")]
    [Authorize(Policy = ProductionPermissions.LaborReport)]
    public async Task<IActionResult> GetMyOpenAsync(CancellationToken ct)
    {
        var dto = await _service.GetOpenAsync(UserId, ct);
        return dto is null ? NoContent() : Ok(dto);
    }

    [HttpGet]
    [Authorize(Policy = ProductionPermissions.LaborRead)]
    public async Task<IActionResult> QueryAsync([FromQuery] string? productionOrderId, [FromQuery] string? userId,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct)
        => Ok(await _service.QueryAsync(productionOrderId, userId, from, to, ct));

    /// <summary>Tổng giờ công theo người và theo lệnh trong khoảng thời gian.</summary>
    [HttpGet("summary")]
    [Authorize(Policy = ProductionPermissions.LaborRead)]
    public async Task<IActionResult> SummaryAsync([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
        => Ok(await _service.SummaryAsync(from, to, ct));
}

/// <summary>Tích hợp ERP theo ISA-95 Part 5 / B2MML (XML).</summary>
[ApiController]
[Route("api/erp/b2mml")]
public class ErpController : ControllerBase
{
    private const int MaxBodyChars = 5_000_000;
    private readonly ErpIntegrationService _service;

    public ErpController(ErpIntegrationService service) => _service = service;

    /// <summary>
    /// Nhận B2MML ProductionSchedule (body XML) → tạo/cập nhật lệnh Planned theo ID của ERP.
    /// Người dùng cần Erp.Manage; hệ thống ERP gọi bằng header X-Internal-Api-Key.
    /// </summary>
    [HttpPost("production-schedule")]
    [Authorize(Policy = ProductionPermissions.ErpManageOrInternal)]
    [Consumes("application/xml", "text/xml")]
    public async Task<IActionResult> ImportScheduleAsync(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var buffer = new char[MaxBodyChars + 1];
        var read = await reader.ReadBlockAsync(buffer, ct);
        if (read > MaxBodyChars) return StatusCode(StatusCodes.Status413PayloadTooLarge);
        var userId = User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Ok(await _service.ImportProductionScheduleAsync(new string(buffer, 0, read), userId, ct));
    }

    /// <summary>B2MML ProductionPerformance cho lệnh hoàn thành trong [from, to).</summary>
    [HttpGet("production-performance")]
    [Authorize(Policy = ProductionPermissions.ErpReadOrInternal)]
    [Produces("application/xml")]
    public async Task<IActionResult> ExportPerformanceAsync([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
        => Content(await _service.ExportProductionPerformanceAsync(from, to, ct), "application/xml", Encoding.UTF8);
}
