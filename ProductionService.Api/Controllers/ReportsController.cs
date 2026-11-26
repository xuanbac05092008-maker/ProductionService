using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.Reporting;

namespace ProductionService.Api.Controllers;

/// <summary>R19 — PR26 báo cáo thống kê (JSON hoặc .xlsx). Báo cáo bảo trì ở ProductionService (GS11).</summary>
[ApiController]
[Route("api/reports")]
public class ReportsController : ControllerBase
{
    private readonly ReportService _service;
    public ReportsController(ReportService service) => _service = service;

    [HttpGet("{type}")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> Get(string type, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        [FromQuery] string groupBy = "Station", [FromQuery] string format = "json", CancellationToken ct = default)
    {
        var table = await _service.BuildAsync(type, from, to, groupBy, ct);
        if (!format.Equals("xlsx", StringComparison.OrdinalIgnoreCase)) return Ok(table.ToJson());

        var bytes = XlsxWriter.Write(table.Type, table.Columns, table.Rows);
        return File(bytes, XlsxWriter.ContentType, $"{table.Type}-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx");
    }
}
