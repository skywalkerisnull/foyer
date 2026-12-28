using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The import pages' own words.</summary>
internal static class ImportWords
{
    public static string Day(Google.Type.Date date) => DayText.Short(date.ToDay());

    /// <summary><c>1 row</c>, <c>5,000 rows</c>.</summary>
    public static string Count(int count, string one, string? many = null) =>
        string.Create(CultureInfo.InvariantCulture, $"{count:N0} {(count == 1 ? one : many ?? one + "s")}");

    /// <summary>How long an uploaded file is kept: "a day", "2 days" or "30 hours".</summary>
    public static string Kept(int hours) => hours switch
    {
        1 => "an hour",
        24 => "a day",
        _ when hours % 24 == 0 => Count(hours / 24, "day"),
        _ => Count(hours, "hour"),
    };

    /// <summary>"three days": as words up to nine, as pages say a few of something.</summary>
    public static string Few(int count, string what) =>
        $"{(count is > 0 and < 10 ? new[] { "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" }[count - 1] : count.ToString(CultureInfo.InvariantCulture))} {what}{(count == 1 ? "" : "s")}";

    /// <summary>Which rows look like repeats and are saved all the same: "2 Apr “Coffee” −$5.00 looks like a repeat, but the bank’s balance counts it."</summary>
    public static string Counted(ImportPlanFile file)
    {
        var named = file.CountedRepeats.Select(r => $"{Day(r.Date)} “{r.Description}” {MoneyText.Format(r.AmountCents)}").ToList();
        var more = file.PossibleDuplicates - named.Count;
        if (more > 0) named.Add(named.Count == 0 ? Count(more, "row") : $"{more} more");
        var which = named.Count < 2 ? string.Concat(named) : string.Join(", ", named[..^1]) + " and " + named[^1];
        return file.PossibleDuplicates == 1 ? $"{which} looks like a repeat, but the bank’s balance counts it." : $"{which} look like repeats, but the bank’s balance counts them.";
    }

    /// <summary>What confirming would do, plainly: "12 new. 85 already here, left out."</summary>
    public static string Plan(ImportCounts counts)
    {
        var parts = new List<string> { Number(counts.NewRows) + " new." };
        if (counts.AlreadyImported > 0) parts.Add(Number(counts.AlreadyImported) + " already here, left out.");
        if (counts.PossibleDuplicates == 1) parts.Add("1 may be a repeat, left out unless you tick it.");
        if (counts.PossibleDuplicates > 1) parts.Add(Number(counts.PossibleDuplicates) + " may be repeats, left out unless you tick them.");
        if (counts.Problems > 0) parts.Add(Number(counts.Problems) + " can't be read.");
        return string.Join(' ', parts);
    }

    /// <summary>What removing imports takes with their transactions: "3 have a category and 1 has a note"; empty when nothing.</summary>
    public static string Lost(IReadOnlyCollection<Import> imports)
    {
        var parts = new List<string>();
        Add(i => i.CategorisedCount, "has a category", "have a category");
        Add(i => i.TransferCount, "is one side of a transfer", "are one side of a transfer");
        Add(i => i.SplitCount, "is split", "are split");
        Add(i => i.NotedCount, "has a note", "have a note");
        Add(i => i.ReconciledCount, "is on a reconciled statement", "are on reconciled statements");
        return parts.Count < 2 ? string.Concat(parts) : string.Join(", ", parts[..^1]) + " and " + parts[^1];

        void Add(Func<Import, int> of, string one, string many)
        {
            if (imports.Sum(of) is > 0 and var count) parts.Add(Count(count, one, many));
        }
    }

    private static string Number(int count) => count.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>What confirming did, in one line.</summary>
    public static string Result(ImportResult result)
    {
        var parts = new List<string> { Count(result.Saved, "transaction") + " imported" };
        if (result.LeftOut > 0) parts.Add(Count(result.LeftOut, "new row") + " left out");
        if (result.DuplicatesLeftOut > 0) parts.Add(Count(result.DuplicatesLeftOut, "possible duplicate") + " left out");
        if (result.AlreadyImported > 0) parts.Add(Count(result.AlreadyImported, "row") + " already there");
        if (result.Problems > 0) parts.Add(Count(result.Problems, "problem row") + " not saved");
        return string.Join(", ", parts) + ".";
    }
}
