namespace Potager.Rules;

/// <summary>Two figures, "60 to 90", one, or none that anyone could give a source for.</summary>
public readonly record struct Span(int? From, int? To);

/// <param name="Days">To harvest.</param>
/// <param name="Apart">In centimetres.</param>
/// <param name="Source">Of both, without the months'.</param>
public sealed record FiguresOf(Span Days, Span Apart, string Source);

/// <summary>What a starting plant came with, looked up again. Only what the family left as it was is ever offered another.</summary>
public static class PlantFigures
{
    /// <summary>What would change, each null when it wouldn't. Null when nothing would.</summary>
    /// <param name="oldDays">It still has the days it first came with.</param>
    /// <param name="oldApart">The same of its spacing.</param>
    public static (Span? Days, Span? Apart)? Instead(Span days, bool oldDays, Span apart, bool oldApart, FiguresOf? known)
    {
        if (known is null) return null;
        Span? d = oldDays && days != known.Days ? known.Days : null, a = oldApart && apart != known.Apart ? known.Apart : null;
        return d is null && a is null ? null : (d, a);
    }

    private const string First = "Gardenate", Factsheet = "Health and Wellbeing Queensland, school veggie gardens factsheet";

    /// <summary>The new figures' source in place of the first one's. The months keep theirs, and the family's own words stay.</summary>
    public static string Source(string before, string now, int most)
    {
        var months = before.IndexOf(PlantMonths.Rest, StringComparison.Ordinal) is >= 0 and var at ? before[..at] : "";
        var was = before[months.Length..];
        if (months.Length > 0 && was.Length > PlantMonths.Rest.Length) was = was[PlantMonths.Rest.Length..];
        // Of the first plants, the factsheet's own had only their months from it.
        if (months.Length == 0 && was.StartsWith(Factsheet, StringComparison.Ordinal)) months = $"Months: {Factsheet}. ";
        else if (was.Length > 0 && !was.Contains(First, StringComparison.Ordinal) && !was.StartsWith(Factsheet, StringComparison.Ordinal)) return before;
        var both = months.Length == 0 ? now : months + PlantMonths.Rest + now;
        return both.Length <= most ? both : both[..(most - 1)] + "…";
    }
}
