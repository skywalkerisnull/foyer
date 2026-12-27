using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>One pasted line: a price, or why it can't be one.</summary>
/// <param name="Text">What was pasted.</param>
/// <param name="Problem">Null when the line is a price that can be saved.</param>
internal sealed record PriceLine(string Text, Security? Security, DateOnly Date, long Micros, string? Problem);

/// <summary>
/// Reads prices pasted from a broker's page or a spreadsheet: a code, a date and a price on each line, or a code and a price, which is then
/// today's. Tabs, semicolons or commas come between them.
/// </summary>
internal static class PriceLines
{
    /// <summary>As many as the API takes at once.</summary>
    private const int Most = 1000;
    private static readonly string[] Dates = ["yyyy-M-d", "d/M/yyyy", "d-M-yyyy", "d MMM yyyy", "d MMMM yyyy", "d-MMM-yyyy", "d/M/yy", "d-MMM-yy", "d MMM yy"];

    public static IReadOnlyList<PriceLine> Read(string? text, IReadOnlyList<Security> securities, DateOnly today, DateOnly latest)
    {
        var (lines, seen) = (new List<PriceLine>(), new HashSet<(string, DateOnly)>());
        foreach (var raw in (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var line = ReadLine(raw, securities, today, latest);
            if (line.Problem is null && !seen.Add((line.Security!.Id, line.Date))) line = line with { Problem = "Another line has this code and date." };
            if (line.Problem is null && seen.Count > Most) line = line with { Problem = $"Only {Most} can be saved at once." };
            lines.Add(line);
        }

        return lines;
    }

    private static PriceLine ReadLine(string raw, IReadOnlyList<Security> securities, DateOnly today, DateOnly latest)
    {
        // A comma may be within a price, so a tab or a semicolon is looked for first.
        var parts = (raw.Contains('\t', StringComparison.Ordinal) ? raw.Split('\t') : raw.Contains(';', StringComparison.Ordinal) ? raw.Split(';') : raw.Split(','))
            .Select(p => p.Trim().Trim('"')).Where(p => p.Length > 0).ToList();
        if (parts.Count == 2) parts.Insert(1, "");
        if (parts.Count != 3) return Wrong("This isn't a code, a date and a price.");

        var code = parts[0];
        var known = securities.Where(s => Same(s.Code)).ToList();
        if (known.Count == 0) known = [.. securities.Where(s => s.PastCodes.Any(Same))];
        if (known.Count != 1) return Wrong(known.Count == 0 ? "Nothing here has this code." : "More than one thing here has this code.");
        var date = today;
        if (parts[1].Length > 0 && !DateOnly.TryParseExact(parts[1], Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return Wrong("The date can't be read. Use one such as 24/12/2026.");
        if (date > latest) return Wrong("This date is still to come.");
        if (!UnitText.TryPrice(parts[2], out var micros) || micros > Holdings.Whole.MostPrice) return Wrong("The price can't be read. Use one such as 98.765.");
        return new(raw, known[0], date, micros, null);

        bool Same(string other) => string.Equals(other, code, StringComparison.OrdinalIgnoreCase);
        PriceLine Wrong(string why) => new(raw, null, default, 0, why);
    }
}
