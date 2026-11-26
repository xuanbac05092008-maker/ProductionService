namespace ProductionService.Application.DTOs;

// ── Giờ công (Labor Management) ─────────────────────────────────────────────
public class ClockInRequestDto
{
    public string ProductionOrderId { get; set; } = default!;
    public string? OperationId { get; set; }
    public string? StationId { get; set; }
    /// <summary>Ghi thay người khác (cần Labor.Manage); bỏ trống = người đang đăng nhập.</summary>
    public string? UserId { get; set; }
    public string? EmployeeCode { get; set; }
    public string? Note { get; set; }
}

public class ClockOutRequestDto
{
    public string? Note { get; set; }
}

public class LaborEntryDto
{
    public string Id { get; set; } = default!;
    public string ProductionOrderId { get; set; } = default!;
    public string? OrderNo { get; set; }
    public string? OperationId { get; set; }
    public string? StationId { get; set; }
    public string UserId { get; set; } = default!;
    public string? EmployeeCode { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset? EndUtc { get; set; }
    public bool IsOpen { get; set; }
    public double Minutes { get; set; }
    public string? Note { get; set; }
}

public class LaborSummaryRowDto
{
    public string Key { get; set; } = default!;
    public string? Label { get; set; }
    public double Hours { get; set; }
    public int Entries { get; set; }
}

public class LaborSummaryDto
{
    public DateTimeOffset FromUtc { get; set; }
    public DateTimeOffset ToUtc { get; set; }
    public double TotalHours { get; set; }
    public List<LaborSummaryRowDto> ByUser { get; set; } = new();
    public List<LaborSummaryRowDto> ByOrder { get; set; } = new();
}

// ── ERP (ISA-95 Part 5 / B2MML) ──────────────────────────────────────────────
public class ErpImportLineDto
{
    public string RequestId { get; set; } = default!;
    /// <summary>Created / Updated / Skipped / Error.</summary>
    public string Action { get; set; } = default!;
    public string? ProductionOrderId { get; set; }
    public string? Message { get; set; }
}

public class ErpImportResultDto
{
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int Errors { get; set; }
    public List<ErpImportLineDto> Lines { get; set; } = new();
}
