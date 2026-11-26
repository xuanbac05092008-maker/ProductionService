namespace ProductionService.Domain.Entities;

/// <summary>
/// Giờ công (MESA-11 Labor Management, ISA-95 PersonnelActual): một người làm cho một lệnh sản xuất
/// từ <see cref="StartUtc"/> tới <see cref="EndUtc"/> (null = đang làm).
/// </summary>
public class LaborEntry
{
    public Guid Id { get; set; }
    public Guid ProductionOrderId { get; set; }
    /// <summary>Công đoạn của lệnh (production_order_operations.id) nếu ghi theo công đoạn.</summary>
    public Guid? OperationId { get; set; }
    public Guid? StationId { get; set; }
    public string UserId { get; set; } = default!;
    public string? EmployeeCode { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset? EndUtc { get; set; }
    public string? Note { get; set; }
    public string? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool IsOpen => EndUtc is null;

    /// <summary>Số phút đã làm; bản ghi đang mở tính tới <paramref name="nowUtc"/>.</summary>
    public double Minutes(DateTimeOffset nowUtc) => Math.Max(0, ((EndUtc ?? nowUtc) - StartUtc).TotalMinutes);
}

public static class LaborErrorCodes
{
    public const string AlreadyOpen = "LABOR_ALREADY_OPEN";
    public const string OrderNotRunnable = "LABOR_ORDER_NOT_RUNNABLE";
    public const string AlreadyClosed = "LABOR_ALREADY_CLOSED";
    public const string NotOwner = "LABOR_NOT_OWNER";
    public const string InvalidRange = "LABOR_INVALID_RANGE";
}
