// R21 — hợp đồng sự kiện cảnh báo gửi NotificationService. Namespace và tên lớp phải khớp bản sao ở
// NotificationService.Application/Messaging/MesAlertEvents.cs (MassTransit khớp theo message type).

namespace MES.Contracts.Notifications;

public class DowntimeAlertEvent
{
    public Guid EventId { get; set; }
    public Guid StationId { get; set; }
    public string? StationCode { get; set; }
    /// <summary><c>Long</c> hoặc <c>UnassignedReason</c>.</summary>
    public string Kind { get; set; } = "Long";
    public DateTimeOffset StartedAtUtc { get; set; }
    public int DurationMin { get; set; }
    public string? LossReasonName { get; set; }
}

public class OeeBelowTargetEvent
{
    public Guid EventId { get; set; }
    public Guid StationId { get; set; }
    public string? StationCode { get; set; }
    public DateOnly ShiftDate { get; set; }
    public string? ShiftCode { get; set; }
    public decimal Oee { get; set; }
    public decimal Target { get; set; }
    public decimal? Availability { get; set; }
    public decimal? Effectiveness { get; set; }
    public decimal? QualityRatio { get; set; }
}

public class AiSignalReceivedEvent
{
    public Guid EventId { get; set; }
    public Guid SignalId { get; set; }
    public string DetectorCode { get; set; } = default!;
    public Guid? StationId { get; set; }
    public string? SubjectLabel { get; set; }
    public decimal Confidence { get; set; }
    /// <summary>Tối đa 300 ký tự.</summary>
    public string ExplanationShort { get; set; } = default!;
}

/// <summary>
/// R22 — cảnh báo xu hướng EWMA/CUSUM/p-chart theo máy (exchange <c>spc.trend.alarm</c>).
/// <see cref="CharacteristicId"/> = <see cref="Guid.Empty"/> khi nguồn là chỉ số OEE theo ca, không phải đặc tính đo.
/// </summary>
public class SpcTrendAlarmEvent
{
    public Guid EventId { get; set; }
    public Guid CharacteristicId { get; set; }
    public Guid? StationId { get; set; }
    public string? StationCode { get; set; }
    /// <summary><c>EWMA</c>, <c>CUSUM</c> hoặc <c>P</c>.</summary>
    public string ChartType { get; set; } = "EWMA";
    /// <summary><c>oee</c>, <c>availability</c>, <c>effectiveness</c>, <c>quality</c> hoặc <c>ng_rate</c>.</summary>
    public string? Metric { get; set; }
    /// <summary><c>Down</c> = giảm (xấu với OEE), <c>Up</c> = tăng (xấu với tỉ lệ NG).</summary>
    public string? Direction { get; set; }
    public DateTimeOffset DetectedAtUtc { get; set; }
    public double Value { get; set; }
    public double Limit { get; set; }
}
