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
    /// <summary>What the source says when there's none.</summary>
    public const string None = "none found";

    /// <summary>What would change, each null when it wouldn't. Null when nothing would. Nobody is offered an empty distance for one they can plan with.</summary>
    /// <param name="oldDays">It still has the days it first came with.</param>
    /// <param name="oldApart">The same of its spacing.</param>
    public static (Span? Days, Span? Apart)? Instead(Span days, bool oldDays, Span apart, bool oldApart, FiguresOf? known)
    {
        if (known is null) return null;
        Span? d = oldDays && days != known.Days ? known.Days : null, a = oldApart && known.Apart.From is not null && apart != known.Apart ? known.Apart : null;
        return d is null && a is null ? null : (d, a);
    }

    private const string First = "Gardenate, sub-tropical Australia", Factsheet = "Health and Wellbeing Queensland, school veggie gardens factsheet";

    /// <summary>The new figures' source in place of the first one's, with the family's own words around it kept, and the months' beside it.</summary>
    /// <param name="months">Whether it still has the months it came with, which these aren't the source of.</param>
    public static string Source(string before, string now, bool months, int most)
    {
        var at = before.IndexOf(PlantMonths.Rest, StringComparison.Ordinal);
        var (whose, was) = at < 0 ? ("", before) : (before[..at], before[(at + PlantMonths.Rest.Length)..]);
        // Where a plant came with both, only its months were the factsheet's.
        var (came, its) = was.Contains($"{Factsheet}, and {First}", StringComparison.Ordinal) ? ($"{Factsheet}, and {First}", Factsheet) : (First, First);
        var known = was.Contains(came, StringComparison.Ordinal);
        if (known && whose.Length == 0 && months) whose = $"{PlantMonths.Whose}{its}. ";
        var rest = known ? was.Replace(came, now, StringComparison.Ordinal) : was.Length == 0 ? now : $"{was}; {now}";
        var both = whose.Length == 0 ? rest : whose + PlantMonths.Rest + rest;
        return both.Length <= most ? both : both[..(most - 1)] + "…";
    }
}
