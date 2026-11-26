namespace ProductionService.Domain.Entities;

/// <summary>
/// Bảng <c>oee_results</c> (R16): kết quả OEE theo máy × ca, lưu <b>đủ phần tử ISO 22400-2</b> để truy vết và gộp đúng
/// (cộng phần tử rồi mới chia).
/// </summary>
public class OeeResult
{
    public Guid Id { get; set; }
    public Guid StationId { get; set; }
    public Guid ShiftConfigId { get; set; }
    public string? ShiftCode { get; set; }
    public DateOnly ShiftDate { get; set; }
    public DateTimeOffset PeriodStartUtc { get; set; }
    public DateTimeOffset PeriodEndUtc { get; set; }

    /// <summary>POT — thời gian vận hành kế hoạch (khung ca, ca đang chạy tính tới hiện tại).</summary>
    public int PotSec { get; set; }
    /// <summary>PDOT — giờ nghỉ kế hoạch + dừng có lý do kế hoạch.</summary>
    public int PdotSec { get; set; }
    /// <summary>PBT = POT − PDOT.</summary>
    public int PbtSec { get; set; }
    /// <summary>ADOT — Down + Offline + Idle chưa gán kế hoạch.</summary>
    public int AdotSec { get; set; }
    /// <summary>AUST — Setup.</summary>
    public int AustSec { get; set; }
    /// <summary>APT = PBT − ADOT − AUST (≥ 0).</summary>
    public int AptSec { get; set; }
    /// <summary>Σ(PRIᵢ × PQᵢ) — tử số E.</summary>
    public decimal PriQtySec { get; set; }
    public decimal ProducedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal ReworkQty { get; set; }
    public decimal? Availability { get; set; }
    /// <summary>E = PriQtySec / APT, không chặn trần.</summary>
    public decimal? Effectiveness { get; set; }
    /// <summary>QR = GQ / PQ — không cộng rework.</summary>
    public decimal? QualityRatio { get; set; }
    public decimal? Oee { get; set; }
    public bool EffectivenessOver100 { get; set; }
    public decimal MissingPriQty { get; set; }
    /// <summary>Tỉ lệ thời gian (ngoài giờ nghỉ) có dữ liệu trạng thái và không Offline.</summary>
    public decimal DataCoverage { get; set; }
    public bool IsFinal { get; set; }
    public int CalcVersion { get; set; }
    public DateTimeOffset CalculatedAtUtc { get; set; }
}
