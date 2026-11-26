using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductionService.Api.Security;
using ProductionService.Application.Services;
using ProductionService.Domain.Services;

namespace ProductionService.Api.Controllers;

/// <summary>R16 — OEE ISO 22400-2: PR18–PR21, PR25.</summary>
[ApiController]
[Route("api/oee")]
public class OeeController : ControllerBase
{
    private readonly OeeService _service;
    private readonly ControlChartService _charts;

    public OeeController(OeeService service, ControlChartService charts)
    {
        _service = service;
        _charts = charts;
    }

    /// <summary>PR18 — gộp theo cấp bằng tổng phần tử thời gian/số lượng.</summary>
    [HttpGet("summary")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> Summary([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, [FromQuery] string level = "Station",
        [FromQuery] Guid? parentId = null, CancellationToken ct = default)
        => Ok(await _service.SummaryAsync(from, to, level, parentId, ct));

    /// <summary>PR19.</summary>
    [HttpGet("trend")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> Trend([FromQuery] Guid? stationId, [FromQuery] Guid? parentId, [FromQuery] DateTimeOffset from,
        [FromQuery] DateTimeOffset to, [FromQuery] string bucket = "Day", CancellationToken ct = default)
        => Ok(await _service.TrendAsync(stationId, parentId, from, to, bucket, ct));

    /// <summary>PR20 — Oee.Read hoặc khóa nội bộ (ProductionService).</summary>
    [HttpGet("results")]
    [Authorize(Policy = ProductionPermissions.OeeReadOrInternal)]
    public async Task<IActionResult> Results([FromQuery] Guid? stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
        => Ok(await _service.ResultsAsync(stationId, from, to, ct));

    /// <summary>PR21 — 202 { jobId, shiftsQueued }; &gt; 93 ngày trả 422 RANGE_TOO_LARGE.</summary>
    [HttpPost("recalculate")]
    [Authorize(Policy = ProductionPermissions.OeeConfig)]
    public async Task<IActionResult> Recalculate([FromBody] OeeRecalculateRequest request, CancellationToken ct)
        => Accepted(await _service.QueueRecalculateAsync(request, ct));

    /// <summary>PR22 — Pareto tổn thất (R18).</summary>
    [HttpGet("losses")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> Losses([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, [FromQuery] Guid? stationId,
        [FromQuery] Guid? parentId, [FromQuery] string groupBy = "Category", CancellationToken ct = default)
        => Ok(await _service.LossesAsync(from, to, stationId, parentId, groupBy, ct));

    /// <summary>PR23 — điểm nghẽn trong line (R18).</summary>
    [HttpGet("bottlenecks")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> Bottlenecks([FromQuery] Guid? parentId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct)
        => Ok(await _service.BottlenecksAsync(parentId, from, to, ct));

    /// <summary>S1 (R22) — EWMA + CUSUM trên OEE/A/P/Q theo ca; &lt; 8 ca trả 422 INSUFFICIENT_SUBGROUPS.</summary>
    [HttpGet("control-chart")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> ControlChart([FromQuery] Guid stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        [FromQuery] string metric = "oee", [FromQuery] double lambda = 0.2, [FromQuery] double l = 3, [FromQuery] double k = 0.5,
        [FromQuery] double h = 5, CancellationToken ct = default)
        => Ok(await _charts.TrendAsync(stationId, from, to, metric, new ControlChartParameters(lambda, l, k, h), ct));

    /// <summary>S2 (R22) — p-chart tỉ lệ NG theo ca của một máy.</summary>
    [HttpGet("ng-chart")]
    [Authorize(Policy = ProductionPermissions.OeeRead)]
    public async Task<IActionResult> NgChart([FromQuery] Guid stationId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        CancellationToken ct = default)
        => Ok(await _charts.NgAsync(stationId, from, to, ct));

    /// <summary>PR25 — chuỗi cho AIService; chỉ <c>window</c> = chế độ collector.</summary>
    [HttpGet("series")]
    [Authorize(Policy = ProductionPermissions.OeeReadOrAggregateScope)]
    public async Task<IActionResult> Series([FromQuery] string? metric, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] string? bucket, [FromQuery] Guid? stationId, [FromQuery] string? window, CancellationToken ct)
        => Ok(await _service.SeriesAsync(metric, from, to, bucket, stationId, window, ct));
}
