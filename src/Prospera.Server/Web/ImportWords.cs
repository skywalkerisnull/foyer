using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The import pages' own words.</summary>
internal static class ImportWords
{
    /// <summary><c>25 Dec 2026</c>.</summary>
    public static string Day(Google.Type.Date date) => Day(new DateOnly(date.Year, date.Month, date.Day));

    public static string Day(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>1 row</c>, <c>5,000 rows</c>.</summary>
    public static string Count(int count, string one, string? many = null) =>
        string.Create(CultureInfo.InvariantCulture, $"{count:N0} {(count == 1 ? one : many ?? one + "s")}");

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
