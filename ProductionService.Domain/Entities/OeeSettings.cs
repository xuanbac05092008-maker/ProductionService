namespace ProductionService.Domain.Entities;

/// <summary>
/// Bảng <c>oee_settings</c> (R32): tham số OEE mặc định nhà máy (<see cref="StationId"/> = null) và ghi đè theo máy.
/// </summary>
public class OeeSettings
{
    public const int DefaultMinorStopThresholdSec = 120;
    public const int DefaultFinalizeAfterHours = 24;

    public Guid Id { get; set; }
    /// <summary>null = mặc định toàn nhà máy.</summary>
    public Guid? StationId { get; set; }
    /// <summary>Mục tiêu OEE 0..1 (thuyết minh: 0,85).</summary>
    public decimal? OeeTarget { get; set; }
    /// <summary>Dừng ngắn hơn ngưỡng tự gán MinorStop, không bắt nhập lý do.</summary>
    public int MinorStopThresholdSec { get; set; } = DefaultMinorStopThresholdSec;
    public int? DowntimeAlertAfterMin { get; set; }
    public int? UnassignedReasonAlertAfterMin { get; set; }
    /// <summary>Sau thời gian này kết quả OEE/sự kiện của ca được chốt.</summary>
    public int FinalizeAfterHours { get; set; } = DefaultFinalizeAfterHours;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string? UpdatedByUserId { get; set; }
}
