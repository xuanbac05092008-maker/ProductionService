namespace ProductionService.Domain.Services;

/// <summary>Tham số biểu đồ kiểm soát (Montgomery, Introduction to SPC, ch. 9 và 7).</summary>
/// <param name="Lambda">EWMA: trọng số λ ∈ (0, 1].</param>
/// <param name="L">EWMA: bội số σ của giới hạn.</param>
/// <param name="K">CUSUM: giá trị tham chiếu k (bội σ).</param>
/// <param name="H">CUSUM: ngưỡng quyết định h (bội σ).</param>
public sealed record ControlChartParameters(double Lambda = 0.2, double L = 3.0, double K = 0.5, double H = 5.0)
{
    public static readonly ControlChartParameters Default = new();
}

/// <summary>Một điểm EWMA; <see cref="Violation"/> = z nằm ngoài [LCL, UCL].</summary>
public sealed record EwmaPoint(int Index, double Value, double Z, double Ucl, double Lcl, bool Violation);

/// <summary>Một điểm CUSUM dạng bảng; vi phạm khi C⁺ hoặc C⁻ vượt H·σ.</summary>
public sealed record CusumPoint(int Index, double Value, double CPlus, double CMinus, double Limit, bool Violation);

/// <summary>Một điểm p-chart; giới hạn đổi theo cỡ mẫu n của từng nhóm.</summary>
public sealed record PChartPoint(int Index, double N, double Defects, double P, double Ucl, double Lcl, bool Violation);

/// <summary>Kết quả EWMA/CUSUM kèm tâm và σ đã ước lượng.</summary>
public sealed record TrendChartResult(double Center, double Sigma, IReadOnlyList<EwmaPoint> Ewma, IReadOnlyList<CusumPoint> Cusum);

public sealed record PChartResult(double PBar, IReadOnlyList<PChartPoint> Points);

/// <summary>
/// R22 — biểu đồ phát hiện trôi chậm trên chuỗi chỉ số theo ca (OEE, A, P, Q) và p-chart tỉ lệ NG theo máy.
/// Tâm = trung bình chuỗi; σ = MR̄/d₂ (d₂ = 1,128) — ước lượng ngắn hạn, không bị thổi phồng bởi chính sự trôi.
/// </summary>
public static class ControlChartCalculator
{
    public const int MinSubgroups = 8;
    public const string InsufficientSubgroups = "INSUFFICIENT_SUBGROUPS";
    private const double D2 = 1.128;

    public static TrendChartResult Trend(IReadOnlyList<double> values, ControlChartParameters? parameters = null)
    {
        var p = parameters ?? ControlChartParameters.Default;
        Validate(p);
        if (values.Count < MinSubgroups)
            throw new InvalidOperationException(InsufficientSubgroups);

        var center = values.Average();
        var sigma = EstimateSigma(values);
        return new TrendChartResult(center, sigma, Ewma(values, center, sigma, p), Cusum(values, center, sigma, p));
    }

    /// <summary>σ = trung bình khoảng biến động liên tiếp / d₂; chuỗi hằng số trả 0.</summary>
    public static double EstimateSigma(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return 0;
        var sum = 0d;
        for (var i = 1; i < values.Count; i++) sum += Math.Abs(values[i] - values[i - 1]);
        return sum / (values.Count - 1) / D2;
    }

    public static IReadOnlyList<EwmaPoint> Ewma(IReadOnlyList<double> values, double center, double sigma, ControlChartParameters p)
    {
        var result = new List<EwmaPoint>(values.Count);
        var z = center;
        var decay = 1 - p.Lambda;
        for (var i = 0; i < values.Count; i++)
        {
            z = p.Lambda * values[i] + decay * z;
            var t = i + 1;
            var width = p.L * sigma * Math.Sqrt(p.Lambda / (2 - p.Lambda) * (1 - Math.Pow(decay, 2 * t)));
            var ucl = center + width;
            var lcl = center - width;
            result.Add(new EwmaPoint(i, values[i], z, ucl, lcl, sigma > 0 && (z > ucl || z < lcl)));
        }
        return result;
    }

    public static IReadOnlyList<CusumPoint> Cusum(IReadOnlyList<double> values, double center, double sigma, ControlChartParameters p)
    {
        var result = new List<CusumPoint>(values.Count);
        var k = p.K * sigma;
        var limit = p.H * sigma;
        double plus = 0, minus = 0;
        for (var i = 0; i < values.Count; i++)
        {
            plus = Math.Max(0, values[i] - (center + k) + plus);
            minus = Math.Max(0, (center - k) - values[i] + minus);
            result.Add(new CusumPoint(i, values[i], plus, minus, limit, sigma > 0 && (plus > limit || minus > limit)));
        }
        return result;
    }

    /// <summary>p-chart: p̄ = Σd/Σn; giới hạn 3σ theo nᵢ, LCL chặn ở 0. Nhóm n = 0 bị bỏ.</summary>
    public static PChartResult PChart(IReadOnlyList<(double N, double Defects)> groups)
    {
        var valid = groups.Where(g => g.N > 0).ToList();
        if (valid.Count < MinSubgroups)
            throw new InvalidOperationException(InsufficientSubgroups);

        var totalN = valid.Sum(g => g.N);
        var pBar = valid.Sum(g => Math.Clamp(g.Defects, 0, g.N)) / totalN;
        var points = new List<PChartPoint>(valid.Count);
        for (var i = 0; i < valid.Count; i++)
        {
            var (n, d) = valid[i];
            var defects = Math.Clamp(d, 0, n);
            var pi = defects / n;
            var width = 3 * Math.Sqrt(pBar * (1 - pBar) / n);
            var ucl = Math.Min(1, pBar + width);
            var lcl = Math.Max(0, pBar - width);
            points.Add(new PChartPoint(i, n, defects, pi, ucl, lcl, pi > ucl || pi < lcl));
        }
        return new PChartResult(pBar, points);
    }

    private static void Validate(ControlChartParameters p)
    {
        if (p.Lambda is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(p.Lambda), "λ phải trong (0, 1].");
        if (p.L <= 0 || p.K < 0 || p.H <= 0) throw new ArgumentOutOfRangeException(nameof(p), "L, h phải > 0; k ≥ 0.");
    }
}
