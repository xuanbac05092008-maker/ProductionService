// CRITICAL: namespace phải trùng MES.Edge (MassTransit dựng URN theo tên CLR) — xem MES.Edge EdgeEventMessages.cs / TelemetryMessages.cs.
namespace MES.Edge.Infrastructure.Messaging.RabbitMq;

/// <summary>Exchange nmi.equipment-state (R10).</summary>
public record EquipmentStateChangedMessage
{
    public Guid     MessageId      { get; init; }
    public string   EdgeNodeId     { get; init; } = string.Empty;
    public string   MachineCode    { get; init; } = string.Empty;
    public string   ConnectorId    { get; init; } = string.Empty;
    public string   State          { get; init; } = string.Empty;
    public string?  PreviousState  { get; init; }
    public DateTime ChangedAtUtc   { get; init; }
    public IReadOnlyList<string> SourceTagCodes { get; init; } = Array.Empty<string>();
}

/// <summary>Exchange nmi.production-count (R10).</summary>
public record ProductionCountMessage
{
    public Guid     MessageId      { get; init; }
    public string   MachineCode    { get; init; } = string.Empty;
    public string   ConnectorId    { get; init; } = string.Empty;
    public DateTime BucketStartUtc { get; init; }
    public double   TotalDelta     { get; init; }
    public double   RejectDelta    { get; init; }
    public long?    CounterValue   { get; init; }
}

/// <summary>Exchange nmi.connector.status (đã có ở Edge).</summary>
public record ConnectorStatusMessage
{
    public Guid     MessageId    { get; init; }
    public DateTime OccurredAt   { get; init; }
    public string   ConnectorId  { get; init; } = string.Empty;
    public string   MachineCode  { get; init; } = string.Empty;
    public string   Status       { get; init; } = string.Empty;
    public string?  ErrorMessage { get; init; }
}
