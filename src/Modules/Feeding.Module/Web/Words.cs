using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>Records in a few words.</summary>
internal static class Words
{
    /// <summary>What a child is called: their name, or which of them they are.</summary>
    public static string Name(IReadOnlyList<Baby> all, Baby baby) => baby.Name.Length > 0 ? baby.Name : $"Child {all.TakeWhile(b => b.Id != baby.Id).Count() + 1}";

    public static string Of(Feed f) => List(
        f.Breast ? f.HasBreastMinutes ? $"Breast {f.BreastMinutes} min" : "Breast" : "",
        f.Ebm ? $"Expressed {Amount(f.HasEbmMl ? f.EbmMl : null, f.EbmNote)}".TrimEnd() : "",
        f.Formula ? $"Formula {Amount(f.HasFormulaMl ? f.FormulaMl : null, f.FormulaNote)}".TrimEnd() : "",
        f.HasOtherMilkFoodId ? $"{(f.OtherMilk.Length > 0 ? f.OtherMilk : "Other milk")} {Amount(f.HasOtherMilkMl ? f.OtherMilkMl : null, "")}".TrimEnd() : "");

    public static string Of(Nappy n) => List(n.Wet == NappySize.Unspecified ? "" : $"Wet {Size(n.Wet)}".TrimEnd(), n.Dirty == NappySize.Unspecified ? "" : $"Dirty {Size(n.Dirty)}".TrimEnd());

    public static string Of(Measurement m) => List(
        m.HasWeightKg ? $"{Figure(m.WeightKg)} kg" : "", m.HasLengthCm ? $"{Figure(m.LengthCm)} cm" : "",
        m.HasHeadCm ? $"head {Figure(m.HeadCm)} cm" : "", m.HasTemperatureC ? $"{Figure(m.TemperatureC)} °C" : "");

    /// <summary>How it was measured, each answer in the words it's chosen by. Nothing for one nobody gave.</summary>
    public static readonly IReadOnlyList<(string Value, string Name)> Scales = [("0", "Not said"), ("1", "Digital baby"), ("2", "Mechanical"), ("3", "Hospital"), ("4", "Digital adult"), ("5", "Other")];
    public static readonly IReadOnlyList<(string Value, string Name)> Methods = [("0", "Not said"), ("1", "Infant mat"), ("4", "Tape"), ("3", "Length board"), ("5", "Hospital board"), ("2", "Height measure"), ("6", "Other")];
    public static readonly IReadOnlyList<(string Value, string Name)> Postures = [("0", "Not said"), ("1", "Lying"), ("2", "Standing")];
    public static readonly IReadOnlyList<(string Value, string Name)> Sites = [("1", "Under the arm"), ("2", "Mouth"), ("3", "Ear"), ("4", "Forehead"), ("5", "Bottom"), ("6", "No contact")];
    public static string Of(ScaleKind of) => Chosen(Scales, (int)of);
    public static string Of(LengthMethod of) => Chosen(Methods, (int)of);
    public static string Of(LengthPosture of) => Chosen(Postures, (int)of);
    public static string Of(TemperatureSite of) => Chosen(Sites, (int)of);
    private static string Chosen(IReadOnlyList<(string Value, string Name)> from, int of) => of == 0 ? "" : from.FirstOrDefault(o => o.Value == of.ToString(System.Globalization.CultureInfo.InvariantCulture)).Name ?? "";

    /// <summary>What was measured. A lone "43 cm" could be two things.</summary>
    public static string NameOf(Measurement m) => m.HasTemperatureC ? "Temperature" : m is { HasWeightKg: true, HasLengthCm: true } ? "Weight and length" : m.HasWeightKg ? "Weight" : m.HasLengthCm ? "Length" : "Head";

    /// <summary>How often it may be given.</summary>
    public static string Rules(Medicine m) => $"At least {m.IntervalHours}h apart{(m.HasMaxDoses ? $", at most {m.MaxDoses} in {m.PeriodHours}h" : "")}";
    /// <summary>The ones that count for this child.</summary>
    public static string Rules(MedicineLimits l) => $"At least {l.IntervalHours}h apart{(l.HasMaxDoses ? $", at most {l.MaxDoses} in {l.PeriodHours}h" : "")}";
    /// <summary>Only what's their own, and nothing when the usual hold.</summary>
    public static string Own(MedicineForBaby m) => List(m.HasIntervalHours ? $"{m.IntervalHours}h apart" : "", m.HasMaxDoses ? $"at most {m.MaxDoses} in {m.PeriodHours}h" : "");

    public static string Figure(double n) => n.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>How much room something takes up: "1.4 MB".</summary>
    public static string Size(long bytes) => bytes < 1_000_000 ? $"{Math.Ceiling(bytes / 1000.0):0} kB" : bytes < 1_000_000_000 ? $"{(bytes / 1e6).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} MB" : $"{(bytes / 1e9).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} GB";

    public static string List(params string[] parts) => string.Join(", ", parts.Where(p => p.Length > 0));

    /// <summary>"Egg", "Egg and Pear", "Egg, Pear and 3 others".</summary>
    public static string And(IReadOnlyList<string> all) => all.Count switch
    {
        0 => "", 1 => all[0], <= 4 => $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}", _ => $"{string.Join(", ", all.Take(2))} and {all.Count - 2} others",
    };

    /// <summary>As the day goes, for the plan.</summary>
    public static readonly IReadOnlyList<(MealOfDay Meal, string Name)> MealsInOrder = [(MealOfDay.Breakfast, "Breakfast"), (MealOfDay.Lunch, "Lunch"), (MealOfDay.Snack, "Snack"), (MealOfDay.Dinner, "Dinner")];
    public static readonly IReadOnlyList<(MealOfDay Meal, string Name)> MealsOfDay = [(MealOfDay.Breakfast, "Breakfast"), (MealOfDay.Lunch, "Lunch"), (MealOfDay.Dinner, "Dinner"), (MealOfDay.Snack, "Snack")];

    /// <summary>With a comma after, when there's anything to say.</summary>
    public static string Before(string words) => words.Length > 0 ? words + ", " : "";

    /// <summary>"GreenishBrown" as "Greenish brown".</summary>
    public static string Spaced(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    public static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    /// <summary>In days for a fortnight, in weeks for three months, and then in months.</summary>
    public static string Age(DateOnly born, DateOnly today)
    {
        var days = today.DayNumber - born.DayNumber;
        if (days < 0) return "Not born yet";
        if (days < 14) return Count(days, "day", "days") + " old";
        var months = (today.Year - born.Year) * 12 + today.Month - born.Month - (today.Day < born.Day ? 1 : 0);
        if (months < 3) return Count(days / 7, "week", "weeks") + " old";
        return months < 24 ? Count(months, "month", "months") + " old" : List(Count(months / 12, "year", "years"), months % 12 > 0 ? Count(months % 12, "month", "months") : "") + " old";
    }

    /// <summary>The same with the days left over: "7 months, 10 days old".</summary>
    public static string AgeToTheDay(DateOnly born, DateOnly today)
    {
        var (days, months) = (today.DayNumber - born.DayNumber, (today.Year - born.Year) * 12 + today.Month - born.Month - (today.Day < born.Day ? 1 : 0));
        if (days < 14 || months >= 24) return Age(born, today);
        var left = months < 3 ? days % 7 : today.DayNumber - born.AddMonths(months).DayNumber;
        return left == 0 ? Age(born, today) : List(months < 3 ? Count(days / 7, "week", "weeks") : Count(months, "month", "months"), Count(left, "day", "days")) + " old";
    }

    private static string Amount(int? ml, string note) => ml is null ? note : $"{ml} mL";
    private static string Size(NappySize size) => size switch { NappySize.Small => "S", NappySize.Medium => "M", NappySize.Large => "L", _ => "" };
}
