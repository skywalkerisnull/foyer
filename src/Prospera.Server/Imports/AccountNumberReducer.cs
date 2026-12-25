using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Prospera.Server.Imports;

/// <summary>
/// Takes account numbers out of bank text: a BSB is removed, and six or more digits, with spaces and hyphens between them allowed,
/// become their last four. Written dates are left alone, unless digits beside them could make the date the end or start of an
/// account number: then it is reduced. 20261225 can't be told from an account number either.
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
            if (!IsDate(date) || MayBeAccountNumber(withoutBsb, date)) continue;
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
        var day = int.Parse(match.Groups["d"].ValueSpan, CultureInfo.InvariantCulture);
        if (match.Groups["name"].Success) return day is >= 1 and <= 31;
        var month = int.Parse(match.Groups["m"].ValueSpan, CultureInfo.InvariantCulture);
        // Month first counts too: this only decides what to leave alone.
        return day >= 1 && month >= 1 && Math.Min(day, month) <= 12 && Math.Max(day, month) <= 31;
    }

    /// <summary>
    /// Whether the digits a date starts with and those just before it are enough for an account number, as in "1234 5678 25 Dec".
    /// Slashes, dots and a whole year between hyphens only appear in dates.
    /// </summary>
    private static bool MayBeAccountNumber(string text, Match date)
    {
        var isShort = date.Groups["short"].Success;
        if (!isShort && !date.Groups["name"].Success) return false;
        var before = 0;
        for (var i = date.Index - 1; i >= 0 && (char.IsDigit(text[i]) || IsSeparator(text[i])); i--)
        {
            if (char.IsDigit(text[i])) before++;
        }

        return before > 0 && before + (isShort ? date.Value.Count(char.IsDigit) : date.Groups["d"].Length) >= 6;
    }

    [GeneratedRegex(@"(?<![\d\p{Pd}])\d{3}\p{Pd}\d{3}(?![\d\p{Pd}])\s?", RegexOptions.CultureInvariant)]
    private static partial Regex Bsb();

    // 2026-12-25; 25/12/2026, 25.12.26; 25-12-2026; 25-12-26; 25/12; 25 Dec 2026, 25DEC26, 25 December.
    // A year after a month's name, or of two digits after hyphens, isn't one when three or more digits follow it: "25 Dec 2012 3456 78" has an account number.
    [GeneratedRegex(
        """
        (?<![\d/.\p{Pd}])
        (?: (?:19|20)[0-9]{2}(?<s>[-/.])(?<m>[0-9]{1,2})\k<s>(?<d>[0-9]{1,2})
          | (?<d>[0-9]{1,2})(?<s>[/.])(?<m>[0-9]{1,2})\k<s>(?:(?:19|20)[0-9]{2}|[0-9]{2})
          | (?<d>[0-9]{1,2})-(?<m>[0-9]{1,2})-(?:(?:19|20)[0-9]{2}|(?<short>[0-9]{2})(?!(?:[\s\p{Pd}]*\d){3}))
          | (?<d>[0-9]{1,2})/(?<m>[0-9]{1,2})(?!/)
          | (?<d>[0-9]{1,2})[\ -]?
            (?<name>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?|september|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)(?!\p{L})
            (?:[\ -]?(?:(?:19|20)[0-9]{2}|[0-9]{2})(?!(?:[\s\p{Pd}]*\d){3}))?
        )
        (?![\d\p{Pd}])
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex WrittenDate();
}
