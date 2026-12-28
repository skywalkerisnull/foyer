using System.Text.RegularExpressions;

namespace Potager.Rules;

/// <param name="Note">What a pair of months can't say: "Seedlings can go in until March."</param>
public sealed record MonthsFor(Climate Climate, SowingWindow Window, string Source, string Note = "");

/// <summary>Whose months a plant has, and what giving it another climate's does to the words that came with them.</summary>
public static partial class PlantMonths
{
    internal const string Rest = "Other figures: ", Whose = "Months: ";

    /// <summary>The climate a plant's months are for: the home's when they're the same there. Null when they're the family's.</summary>
    /// <param name="its">Whose it was given.</param>
    public static Climate? Of(SowingWindow? window, Climate? its, IEnumerable<MonthsFor> known, Climate home) => its is not null && known.Any(m => m.Climate == home && m.Window == window) ? home : its;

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
        var both = rest.Length == 0 ? $"{Whose}{now.Source}" : $"{Whose}{now.Source}. {Rest}{rest}";
        return both.Length <= most ? both : both[..(most - 1)] + "…";
    }

    /// <summary>A plant's source, in a sentence: "Months from A. Other figures from B."</summary>
    public static string Says(string source)
    {
        var said = source.StartsWith(Whose, StringComparison.Ordinal) ? "Months from " + source[Whose.Length..].Replace(Rest, "Other figures from ", StringComparison.Ordinal) : "Figures from " + source;
        return said[^1] is '.' or '…' ? said : said + ".";
    }

    /// <summary>What to say when nobody has read any months for where home is. Empty when there are some, or the plants' own are for there.</summary>
    /// <param name="theirs">The climates the plants' months are for.</param>
    public static string NoneYet(Climate home, IEnumerable<MonthsFor> known, IEnumerable<Climate> theirs)
    {
        List<string> whose = [.. theirs.Where(c => c != home).Distinct().Order().Select(c => Name(c))];
        return home == Climate.Unknown || whose.Count == 0 || known.Any(m => m.Climate == home) ? "" : $"We have no months for {Name(home)} yet: these are for {JobRules.List(whose)}, so go by what does well near you.";
    }

    /// <summary>What to say of one plant whose months nobody has a source for. Empty when there is one, or they're the family's.</summary>
    /// <param name="its">As <see cref="Of"/> has it.</param>
    public static string Unchecked(SowingWindow? window, Climate? its, IEnumerable<MonthsFor> known) =>
        its is not { } climate || known.Any(m => m.Climate == climate && (window is null || m.Window == window)) ? "" : window is null ? $"We've found no months for it in {Name(climate)}, so go by what does well near you." : "We couldn't check these months, so go by what does well near you.";

    /// <summary>The family's own words stay; what was said of another climate's months goes.</summary>
    public static string Note(string before, IEnumerable<MonthsFor> known, MonthsFor now, int most)
    {
        var left = known.Where(m => m.Note.Length > 0 && m != now).Aggregate(Came().Replace(before, ""), (text, m) => text.Replace(m.Note, "", StringComparison.Ordinal));
        if (now.Note.Length > 0 && !left.Contains(now.Note, StringComparison.Ordinal)) left = $"{left} {now.Note}";
        left = Spaces().Replace(left, " ").Trim();
        return left.Length <= most ? left : before;
    }

    /// <summary>What the starting plants' notes say of the months they came with.</summary>
    [GeneratedRegex("(Seedlings can go in until|It can be sown again in) [A-Z][a-z]+\\.")] private static partial Regex Came();
    [GeneratedRegex(" {2,}")] private static partial Regex Spaces();
}
