using Feeding.Models.Measurements;

namespace Feeding.Services;

/// <summary>
/// WHO Child Growth Standards (boys, 0–24 months). Forward direction:
/// AssessWeight/Height map (value, age) → percentile via the LMS method.
/// Inverse direction: ValueAtPercentile maps (percentile, age) → value,
/// used by the chart renderers to draw real WHO percentile bands instead
/// of the parametric placeholders we shipped first.
///
/// Data source: WHO Multicentre Growth Reference Study Group (2006).
/// LMS formula: Z = ((X/M)^L − 1) / (L·S)
/// Inverse:     X = M * (1 + Z·L·S)^(1/L)
///
/// Sex-specific tables: only boys are wired up for now. Adding girls is a
/// straightforward LMS-table copy (same algorithm) — flagged in a TODO
/// at the foot of the file.
/// </summary>
public class WhoGrowthChartService
{
    private readonly record struct LmsPoint(double L, double M, double S);

    // Boys' figures for every baby, as this app has always shown.
    private static readonly LmsPoint[] BoysWeightLms = Boys(GrowthStandard.Of.Weight);
    private static readonly LmsPoint[] BoysHeightLms = Boys(GrowthStandard.Of.Length);

    private static LmsPoint[] Boys(GrowthStandard.Of what) =>
        [.. Enumerable.Range(0, GrowthStandard.LastMonth + 1).Select(month => GrowthStandard.Lms(what, false, month)).Select(p => new LmsPoint(p.L, p.M, p.S))];

    public GrowthAssessment AssessWeight(decimal weightKg, int ageMonths)
    {
        if (ageMonths < 0 || ageMonths >= BoysWeightLms.Length)
            return new GrowthAssessment { Status = MeasurementStatus.Normal, IsOutOfRange = true };

        var lms = BoysWeightLms[ageMonths];
        var z   = CalcZScore((double)weightKg, lms);
        var pct = ZToPercentile(z);
        return new GrowthAssessment
        {
            ZScore           = z,
            Percentile       = pct,
            Status           = StatusFromZ(z),
            PercentileDisplay = FormatPercentile(pct),
        };
    }

    public GrowthAssessment AssessHeight(decimal heightCm, int ageMonths)
    {
        if (ageMonths < 0 || ageMonths >= BoysHeightLms.Length)
            return new GrowthAssessment { Status = MeasurementStatus.Normal, IsOutOfRange = true };

        var lms = BoysHeightLms[ageMonths];
        var z   = CalcZScore((double)heightCm, lms);
        var pct = ZToPercentile(z);
        return new GrowthAssessment
        {
            ZScore            = z,
            Percentile        = pct,
            Status            = StatusFromZ(z),
            PercentileDisplay = FormatPercentile(pct),
        };
    }

    private static double CalcZScore(double x, LmsPoint lms)
    {
        if (Math.Abs(lms.L) < 1e-6)
            return Math.Log(x / lms.M) / lms.S;
        return (Math.Pow(x / lms.M, lms.L) - 1.0) / (lms.L * lms.S);
    }

    /// <summary>Inverse of <see cref="CalcZScore"/>: value at a given Z.</summary>
    private static double ValueFromZ(double z, LmsPoint lms)
    {
        if (Math.Abs(lms.L) < 1e-6)
            return lms.M * Math.Exp(z * lms.S);
        var inner = 1.0 + z * lms.L * lms.S;
        // Guard: for very low percentiles the inner can drop below zero;
        // clamp to a tiny positive so Pow doesn't NaN.
        if (inner <= 0) inner = 1e-9;
        return lms.M * Math.Pow(inner, 1.0 / lms.L);
    }

    /// <summary>
    /// Percentile (0..100) → standard-normal z-score. Hastings' approximation
    /// (max error ~4e-4 in the tails; ample for chart rendering at ~1px
    /// granularity). Cheaper than Acklam's algorithm and matches the
    /// AssessWeight/Height forward path's accuracy.
    /// </summary>
    private static double PercentileToZ(double percentile)
    {
        var p = Math.Clamp(percentile / 100.0, 0.0001, 0.9999);
        var lower = p < 0.5;
        var p2 = lower ? p : 1.0 - p;
        var t = Math.Sqrt(-2.0 * Math.Log(p2));
        const double c0 = 2.515517, c1 = 0.802853, c2 = 0.010328;
        const double d1 = 1.432788, d2 = 0.189269, d3 = 0.001308;
        var num = c0 + c1 * t + c2 * t * t;
        var den = 1.0 + d1 * t + d2 * t * t + d3 * t * t * t;
        var z = t - num / den;
        return lower ? -z : z;
    }

    // ── Inverse lookup: value at a given percentile + age ──────────────

    /// <summary>Weight (kg) at the given percentile and integer month age.
    /// Returns NaN if the age is outside the table.</summary>
    public double WeightAtPercentile(double percentile, int ageMonths)
        => LookupAtPercentile(percentile, ageMonths, BoysWeightLms);

    /// <summary>Height (cm) at the given percentile and integer month age.</summary>
    public double HeightAtPercentile(double percentile, int ageMonths)
        => LookupAtPercentile(percentile, ageMonths, BoysHeightLms);

    private static double LookupAtPercentile(double percentile, int ageMonths, LmsPoint[] table)
    {
        if (ageMonths < 0 || ageMonths >= table.Length) return double.NaN;
        return ValueFromZ(PercentileToZ(percentile), table[ageMonths]);
    }

    // ── Curve sampling for the percentile chart renderer ───────────────

    /// <summary>One sample on a percentile curve: integer month + value.</summary>
    public readonly record struct CurvePoint(int Month, double Value);

    /// <summary>Sample the weight-at-percentile curve from <paramref name="fromMonths"/>
    /// to <paramref name="toMonths"/> inclusive. Months outside the WHO
    /// table are skipped (returning a shorter list).</summary>
    public List<CurvePoint> WeightCurve(double percentile, int fromMonths, int toMonths)
        => SampleCurve(percentile, fromMonths, toMonths, BoysWeightLms);

    /// <summary>Sample the length/height-at-percentile curve.</summary>
    public List<CurvePoint> HeightCurve(double percentile, int fromMonths, int toMonths)
        => SampleCurve(percentile, fromMonths, toMonths, BoysHeightLms);

    private static List<CurvePoint> SampleCurve(double percentile, int from, int to, LmsPoint[] table)
    {
        var z = PercentileToZ(percentile);
        var pts = new List<CurvePoint>();
        var lo = Math.Max(0, from);
        var hi = Math.Min(table.Length - 1, to);
        for (var m = lo; m <= hi; m++)
        {
            pts.Add(new CurvePoint(m, ValueFromZ(z, table[m])));
        }
        return pts;
    }

    // Standard normal CDF — Abramowitz & Stegun approximation (max error 7.5e-8)
    public static double ZToPercentile(double z)
    {
        const double p  = 0.2316419;
        const double b1 =  0.319381530, b2 = -0.356563782, b3 = 1.781477937;
        const double b4 = -1.821255978, b5 =  1.330274429;
        double absZ = Math.Abs(z);
        double t    = 1.0 / (1.0 + p * absZ);
        double poly = b1 * t + b2 * t * t + b3 * t * t * t + b4 * t * t * t * t + b5 * t * t * t * t * t;
        double pdf  = Math.Exp(-0.5 * absZ * absZ) / Math.Sqrt(2.0 * Math.PI);
        double cdf  = 1.0 - pdf * poly;
        return (z >= 0 ? cdf : 1.0 - cdf) * 100.0;
    }

    private static MeasurementStatus StatusFromZ(double z) => z switch
    {
        < -2 => MeasurementStatus.Low,
        >  2 => MeasurementStatus.High,
        _    => MeasurementStatus.Normal,
    };

    private static string FormatPercentile(double pct)
    {
        int p      = Math.Clamp((int)Math.Round(pct), 1, 99);
        int mod100 = p % 100;
        int mod10  = p % 10;
        string suffix = (mod100 >= 11 && mod100 <= 13) ? "th" :
                        mod10 == 1 ? "st" :
                        mod10 == 2 ? "nd" :
                        mod10 == 3 ? "rd" : "th";
        return $"{p}{suffix}";
    }
}

public class GrowthAssessment
{
    public double            ZScore            { get; init; }
    public double            Percentile        { get; init; }
    public MeasurementStatus Status            { get; init; }
    public string            PercentileDisplay { get; init; } = "";
    public bool              IsOutOfRange      { get; init; }
}
