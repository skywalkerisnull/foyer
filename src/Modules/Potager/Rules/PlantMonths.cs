using System.Text.RegularExpressions;

namespace Potager.Rules;

/// <param name="Note">What a pair of months can't say: "Seedlings can go in until March."</param>
public sealed record MonthsFor(Climate Climate, SowingWindow Window, string Source, string Note = "");

/// <summary>Whose months a plant has, and what giving it another climate's does to the words that came with them.</summary>
public static partial class PlantMonths
{
    private const string Rest = "Other figures: ";

    /// <summary>The climate a plant's months are for, the home's own first when they're the same in several. Null when they're the family's.</summary>
    public static Climate? Of(SowingWindow? window, IEnumerable<MonthsFor> known, Climate home) =>
        window is not { } w ? null : known.Where(m => m.Window == w).OrderByDescending(m => m.Climate == home).ThenBy(m => m.Climate).Select(m => (Climate?)m.Climate).FirstOrDefault();

    /// <summary>What the months would be here, when they're others.</summary>
    public static MonthsFor? Instead(SowingWindow? window, IEnumerable<MonthsFor> known, Climate home) => known.FirstOrDefault(m => m.Climate == home && m.Window != window);

    /// <summary>In a sentence: "These months are for the subtropics."</summary>
    public static string Name(Climate? climate) => climate switch
    {
        Climate.Tropical => "the tropics", Climate.Subtropical => "the subtropics", Climate.WarmTemperate => "a warm temperate climate", Climate.CoolTemperate => "a cool temperate climate", Climate.Arid => "a dry climate", _ => "",
    };

    /// <summary>The new months' source, and what was there before for the other figures.</summary>
    public static string Source(string before, MonthsFor now, int most)
    {
        var rest = before.IndexOf(Rest, StringComparison.Ordinal) is >= 0 and var at ? before[(at + Rest.Length)..] : before;
        var both = rest.Length == 0 ? $"Months: {now.Source}" : $"Months: {now.Source}. {Rest}{rest}";
        return both.Length <= most ? both : both[..(most - 1)] + "…";
    }

    /// <summary>The family's own words stay; what was said of another climate's months goes.</summary>
    public static string Note(string before, IEnumerable<MonthsFor> known, MonthsFor now, int most)
    {
        var left = known.Where(m => m.Note.Length > 0 && m != now).Aggregate(before, (text, m) => text.Replace(m.Note, "", StringComparison.Ordinal));
        if (now.Note.Length > 0 && !left.Contains(now.Note, StringComparison.Ordinal)) left = $"{left} {now.Note}";
        left = Spaces().Replace(left, " ").Trim();
        return left.Length <= most ? left : before;
    }

    [GeneratedRegex(" {2,}")] private static partial Regex Spaces();
}
