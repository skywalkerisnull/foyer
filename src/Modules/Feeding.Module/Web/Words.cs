using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>Records in a few words.</summary>
internal static class Words
{
    public static string Of(Feed f) => List(
        f.Breast ? f.HasBreastMinutes ? $"Breast {f.BreastMinutes} min" : "Breast" : "",
        f.Ebm ? $"Expressed {Amount(f.HasEbmMl ? f.EbmMl : null, f.EbmNote)}".TrimEnd() : "",
        f.Formula ? $"Formula {Amount(f.HasFormulaMl ? f.FormulaMl : null, f.FormulaNote)}".TrimEnd() : "");

    public static string Of(Nappy n) => List(n.Wet == NappySize.Unspecified ? "" : $"Wet {Size(n.Wet)}", n.Dirty == NappySize.Unspecified ? "" : $"Dirty {Size(n.Dirty)}");

    public static string Of(Measurement m) => List(
        m.HasWeightKg ? $"{Figure(m.WeightKg)} kg" : "", m.HasLengthCm ? $"{Figure(m.LengthCm)} cm" : "",
        m.HasHeadCm ? $"{(m.HasLengthCm ? "head " : "")}{Figure(m.HeadCm)} cm" : "", m.HasTemperatureC ? $"{Figure(m.TemperatureC)} °C" : "");

    /// <summary>How often it may be given.</summary>
    public static string Rules(Medicine m) => $"At least {m.IntervalHours}h apart{(m.HasMaxDoses ? $", at most {m.MaxDoses} in {m.PeriodHours}h" : "")}";

    public static string Figure(double n) => n.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    public static string List(params string[] parts) => string.Join(", ", parts.Where(p => p.Length > 0));

    /// <summary>With a comma after, when there's anything to say.</summary>
    public static string Before(string words) => words.Length > 0 ? words + ", " : "";

    /// <summary>"GreenishBrown" as "Greenish brown".</summary>
    public static string Spaced(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    public static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    private static string Amount(int? ml, string note) => ml is null ? note : $"{ml} mL";
    private static string Size(NappySize size) => size switch { NappySize.Small => "S", NappySize.Medium => "M", _ => "L" };
}
