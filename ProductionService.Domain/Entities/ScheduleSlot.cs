namespace ProductionService.Domain.Entities;

/// <summary>
/// Khung giờ máy/nhân lực gán cho một ProductionOrder tại một Station
/// (Station master data thuộc ConfigService).
/// </summary>
public class ScheduleSlot
{
    public Guid Id { get; set; }
    public Guid ProductionOrderId { get; set; }
    public Guid StationId { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public string? AssignedUserId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool OverlapsWith(DateTimeOffset start, DateTimeOffset end)
        => StartUtc < end && start < EndUtc;
}
