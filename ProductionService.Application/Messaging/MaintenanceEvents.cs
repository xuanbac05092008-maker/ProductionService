using System;

namespace ProductionService.Application.Messaging;

/// <summary>R20b — kế hoạch bảo trì sắp đến hạn (NotificationService tiêu thụ).</summary>
public class MaintenanceDueEvent
{
    public Guid PlanId { get; set; }
    public string PlanCode { get; set; } = default!;
    public string PlanName { get; set; } = default!;
    public Guid AssetId { get; set; }
    public string AssetCode { get; set; } = default!;
    public Guid? StationId { get; set; }
    public string TriggerType { get; set; } = default!;
    public DateTimeOffset? NextDueAtUtc { get; set; }
    public DateTimeOffset DetectedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>R20b — kế hoạch bảo trì đã quá hạn.</summary>
public sealed class MaintenanceOverdueEvent : MaintenanceDueEvent
{
}
