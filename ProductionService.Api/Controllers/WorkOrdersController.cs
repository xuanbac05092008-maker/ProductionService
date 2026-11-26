using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.DTOs;
using ProductionService.Application.Services;

namespace ProductionService.Api.Controllers;

[ApiController]
[Route("api/work-orders")]
public class WorkOrdersController : ControllerBase
{
    private readonly WorkOrderService _service;

    public WorkOrdersController(WorkOrderService service) => _service = service;

    private string? UserId => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

    /// <summary>PR1 — lọc thêm stationId (công đoạn hoặc lịch), priority, from/to (theo ngày bắt đầu kế hoạch, thiếu thì hạn giao).</summary>
    [HttpGet]
    [Authorize(Policy = ProductionPermissions.WorkOrdersRead)]
    public async Task<IActionResult> GetAllAsync([FromQuery] string? status, [FromQuery] string? partId, [FromQuery] string? search,
        [FromQuery] Guid? stationId, [FromQuery] int? priority, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct)
        => Ok(await _service.GetAllAsync(status, partId, search, stationId, priority, from, to, ct));

    [HttpGet("{id}")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersRead)]
    public async Task<IActionResult> GetByIdAsync(string id, CancellationToken ct)
    {
        var dto = await _service.GetByIdAsync(id, ct);
        return dto is null ? NotFound() : Ok(dto);
    }

    [HttpPost]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> CreateAsync([FromBody] CreateProductionOrderRequestDto request, CancellationToken ct)
    {
        var dto = await _service.CreateAsync(request, UserId, ct);
        return dto is null ? BadRequest(new { message = "Invalid PartId or Quantity." }) : Ok(dto);
    }

    [HttpPut("{id}")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> UpdateAsync(string id, [FromBody] UpdateProductionOrderRequestDto request, CancellationToken ct)
    {
        var dto = await _service.UpdateAsync(id, request, ct);
        return dto is null ? NotFound(new { message = "Not found or not editable (only Planned orders can be updated)." }) : Ok(dto);
    }

    [HttpDelete("{id}")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> DeleteAsync(string id, CancellationToken ct)
        => await _service.DeleteAsync(id, ct) ? NoContent() : NotFound(new { message = "Not found or not deletable (only Planned orders can be deleted)." });

    [HttpPost("{id}/release")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> ReleaseAsync(string id, CancellationToken ct)
        => Result(await _service.ReleaseAsync(id, UserId, ct));

    [HttpPatch("{id}/approval-status")]
    [Authorize(Policy = "InternalService")]
    public async Task<IActionResult> ApplyApprovalStatusAsync(string id, [FromQuery] string? statusCode,
        [FromQuery] string? reason, CancellationToken ct)
        => Result(await _service.ApplyApprovalStatusAsync(id, statusCode, ct));

    [HttpPost("{id}/dispatch")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> DispatchAsync(string id, CancellationToken ct)
        => Result(await _service.DispatchAsync(id, ct));

    [HttpPost("{id}/start")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> StartAsync(string id, CancellationToken ct)
        => Result(await _service.StartAsync(id, ct));

    /// <summary>Quy tắc 14: <c>force=true</c> (bỏ qua công đoạn chưa xong) cần quyền WorkOrders.Manage.</summary>
    [HttpPost("{id}/complete")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> CompleteAsync(string id, [FromQuery] bool force, CancellationToken ct)
    {
        if (force && !await PermissionHandler.HasPermissionAsync(HttpContext, ProductionPermissions.WorkOrdersManage)) return Forbid();
        return Result(await _service.CompleteAsync(id, force, ct));
    }

    [HttpPost("{id}/close")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> CloseAsync(string id, CancellationToken ct)
        => Result(await _service.CloseAsync(id, ct));

    [HttpPost("{id}/cancel")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> CancelAsync(string id, CancellationToken ct)
        => Result(await _service.CancelAsync(id, ct));

    /// <summary>PR3.</summary>
    [HttpPost("{id}/hold")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> HoldAsync(string id, [FromBody] ReasonRequest request, CancellationToken ct)
        => Result(await _service.HoldAsync(id, request.Reason, ct));

    /// <summary>PR4.</summary>
    [HttpPost("{id}/resume")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersManage)]
    public async Task<IActionResult> ResumeAsync(string id, CancellationToken ct)
        => Result(await _service.ResumeAsync(id, ct));

    /// <summary>PR5.</summary>
    [HttpGet("{id}/operations")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersRead)]
    public async Task<IActionResult> GetOperationsAsync(string id, CancellationToken ct)
        => Result(await _service.GetOperationsAsync(id, ct));

    /// <summary>PR6.</summary>
    [HttpPost("{id}/operations/{opId:guid}/start")]
    [Authorize(Policy = ProductionPermissions.ProductionReport)]
    public async Task<IActionResult> StartOperationAsync(string id, Guid opId, CancellationToken ct)
        => Result(await _service.ChangeOperationAsync(id, opId, WorkOrderService.OperationAction.Start, ct));

    [HttpPost("{id}/operations/{opId:guid}/pause")]
    [Authorize(Policy = ProductionPermissions.ProductionReport)]
    public async Task<IActionResult> PauseOperationAsync(string id, Guid opId, CancellationToken ct)
        => Result(await _service.ChangeOperationAsync(id, opId, WorkOrderService.OperationAction.Pause, ct));

    [HttpPost("{id}/operations/{opId:guid}/complete")]
    [Authorize(Policy = ProductionPermissions.ProductionReport)]
    public async Task<IActionResult> CompleteOperationAsync(string id, Guid opId, CancellationToken ct)
        => Result(await _service.ChangeOperationAsync(id, opId, WorkOrderService.OperationAction.Complete, ct));

    /// <summary>PR7 — header tùy chọn <c>Idempotency-Key</c> (UUID).</summary>
    [HttpPost("{id}/reports")]
    [Authorize(Policy = ProductionPermissions.ProductionReport)]
    public async Task<IActionResult> ReportAsync(string id, [FromBody] CreateProductionReportRequest request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey, CancellationToken ct)
    {
        var dto = await _service.ReportAsync(id, request, UserId ?? "unknown", idempotencyKey, ct);
        return dto is null ? NotFound() : StatusCode(StatusCodes.Status201Created, dto);
    }

    /// <summary>PR8.</summary>
    [HttpGet("{id}/reports")]
    [Authorize(Policy = ProductionPermissions.WorkOrdersRead)]
    public async Task<IActionResult> GetReportsAsync(string id, CancellationToken ct)
        => Result(await _service.GetReportsAsync(id, ct));

    private IActionResult Result(object? dto) => dto is null ? NotFound() : Ok(dto);
}

/// <summary>PR9 — hủy báo cáo sản lượng (người tạo hoặc WorkOrders.Manage, trong 24 giờ).</summary>
[ApiController]
[Route("api/production-reports")]
public class ProductionReportsController : ControllerBase
{
    private readonly WorkOrderService _service;

    public ProductionReportsController(WorkOrderService service) => _service = service;

    [HttpPost("{id:guid}/void")]
    [Authorize(Policy = ProductionPermissions.ProductionReport)]
    public async Task<IActionResult> VoidAsync(Guid id, [FromBody] ReasonRequest request, CancellationToken ct)
    {
        var userId = User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        var isManager = await PermissionHandler.HasPermissionAsync(HttpContext, ProductionPermissions.WorkOrdersManage);
        return await _service.VoidReportAsync(id, request.Reason, userId, isManager, ct) ? NoContent() : NotFound();
    }
}
