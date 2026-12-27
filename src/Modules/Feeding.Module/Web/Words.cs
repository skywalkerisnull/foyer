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

    /// <summary>"Egg", "Egg and Pear", "Egg, Pear and 3 others".</summary>
    public static string And(IReadOnlyList<string> all) => all.Count switch
    {
        0 => "", 1 => all[0], <= 4 => $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}", _ => $"{string.Join(", ", all.Take(2))} and {all.Count - 2} others",
    };

    public static readonly IReadOnlyList<(MealOfDay Meal, string Name)> MealsOfDay = [(MealOfDay.Breakfast, "Breakfast"), (MealOfDay.Lunch, "Lunch"), (MealOfDay.Dinner, "Dinner"), (MealOfDay.Snack, "Snack")];

    /// <summary>With a comma after, when there's anything to say.</summary>
    public static string Before(string words) => words.Length > 0 ? words + ", " : "";

    /// <summary>"GreenishBrown" as "Greenish brown".</summary>
    public static string Spaced(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    public static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    private static string Amount(int? ml, string note) => ml is null ? note : $"{ml} mL";
    private static string Size(NappySize size) => size switch { NappySize.Small => "S", NappySize.Medium => "M", _ => "L" };
}
