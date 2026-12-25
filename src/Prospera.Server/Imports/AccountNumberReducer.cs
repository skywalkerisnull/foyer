using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Prospera.Server.Imports;

/// <summary>
/// Takes account numbers out of bank text: a BSB is removed, and six or more digits, with spaces and hyphens between them allowed,
/// become their last four. Written dates are left alone; 20261225 can't be told from an account number, so it is reduced.
/// </summary>
public static partial class AccountNumberReducer
{
    public static string Reduce(string text)
    {
        var withoutBsb = Bsb().Replace(text, "");
        var result = new StringBuilder(withoutBsb.Length);
        var from = 0;
        foreach (Match date in WrittenDate().Matches(withoutBsb))
        {
            if (!IsDate(date)) continue;
            ReduceRuns(withoutBsb.AsSpan(from, date.Index - from), result);
            result.Append(date.ValueSpan);
            from = date.Index + date.Length;
        }

        ReduceRuns(withoutBsb.AsSpan(from), result);
        return result.ToString().Trim();
    }

    private static void ReduceRuns(ReadOnlySpan<char> text, StringBuilder result)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsDigit(text[i]))
            {
                result.Append(text[i++]);
                continue;
            }

            int start = i, end = i, digits = 0;
            for (; i < text.Length && (char.IsDigit(text[i]) || IsSeparator(text[i])); i++)
            {
                if (!char.IsDigit(text[i])) continue;
                digits++;
                end = i + 1;
            }

            i = end;
            if (digits < 6)
            {
                result.Append(text[start..end]);
                continue;
            }

            var skip = digits - 4;
            foreach (var c in text[start..end])
            {
                if (char.IsDigit(c) && skip-- <= 0) result.Append(c);
            }
        }
    }

    private static bool IsSeparator(char c) => char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation;

    private static bool IsDate(Match match)
    {
        if (match.Groups["name"].Success) return true;
        var day = int.Parse(match.Groups["d"].ValueSpan, CultureInfo.InvariantCulture);
        var month = int.Parse(match.Groups["m"].ValueSpan, CultureInfo.InvariantCulture);
        // Month first counts too: this only decides what to leave alone.
        return day >= 1 && month >= 1 && Math.Min(day, month) <= 12 && Math.Max(day, month) <= 31;
    }

    [GeneratedRegex(@"(?<![\d\p{Pd}])\d{3}\p{Pd}\d{3}(?![\d\p{Pd}])\s?", RegexOptions.CultureInvariant)]
    private static partial Regex Bsb();

    // 2026-12-25; 25/12/2026, 25-12-26, 25.12.2026; 25/12; 25 Dec 2026, 25DEC26, 25 Dec.
    [GeneratedRegex(
        """
        (?<![\d/.\p{Pd}])
        (?: (?:19|20)[0-9]{2}(?<s>[-/.])(?<m>[0-9]{1,2})\k<s>(?<d>[0-9]{1,2})
          | (?<d>[0-9]{1,2})(?<s>[-/.])(?<m>[0-9]{1,2})\k<s>(?:(?:19|20)[0-9]{2}|[0-9]{2})
          | (?<d>[0-9]{1,2})/(?<m>[0-9]{1,2})(?!/)
          | [0-9]{1,2}[\ -]?(?<name>jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]{0,6}(?:[\ -]?(?:(?:19|20)[0-9]{2}|[0-9]{2}))?
        )
        (?![\d\p{Pd}])
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex WrittenDate();
}
