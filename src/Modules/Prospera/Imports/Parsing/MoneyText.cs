namespace Prospera.Server.Imports.Parsing;

/// <summary>Reads written money as whole cents, exactly or not at all.</summary>
internal static class MoneyText
{
    private const string Unreadable = "The amount can't be read.";
    private const string TooPrecise = "The amount has more than two decimal places.";
    private const string TooLarge = "The amount is too large.";

    /// <summary>Null when <paramref name="cents"/> was read, otherwise why not.</summary>
    public static string? Read(string text, out long cents)
    {
        cents = 0;
        var rest = text.AsSpan().Trim();
        if (rest.Length > 100) return Unreadable;

        var debit = TryTrimEnd(ref rest, "DR");
        var credit = !debit && TryTrimEnd(ref rest, "CR");
        int minus = 0, plus = 0;
        if (rest is ['(', .. var inside, ')'])
        {
            rest = inside.Trim();
            minus++;
        }

        TryTrimEnd(ref rest, "AUD");
        if (rest is [.. var before, '-' or '\u2212' or '+'])
        {
            if (rest[^1] == '+') plus++;
            else minus++;
            rest = before.TrimEnd();
        }

        // A sign and a currency, in either order.
        var currency = false;
        while (rest.Length > 0)
        {
            if (rest[0] is '-' or '\u2212')
            {
                minus++;
                rest = rest[1..];
            }
            else if (rest[0] == '+')
            {
                plus++;
                rest = rest[1..];
            }
            else if (!currency && (TryTrimStart(ref rest, "A$") || TryTrimStart(ref rest, "AUD") || TryTrimStart(ref rest, "$")))
            {
                currency = true;
            }
            else
            {
                break;
            }

            rest = rest.TrimStart();
        }

        // "-45.00 DR" says the same thing twice; "-45.00 CR" contradicts itself.
        if (minus + plus > 1 || (credit && minus > 0) || (debit && plus > 0)) return Unreadable;
        if (ReadDigits(rest, out cents) is { } problem) return problem;
        if (debit || minus > 0) cents = -cents;
        return null;
    }

    private static string? ReadDigits(ReadOnlySpan<char> text, out long cents)
    {
        cents = 0;
        var point = text.IndexOf('.');
        var whole = point < 0 ? text : text[..point];
        var fraction = point < 0 ? [] : text[(point + 1)..];
        if (whole.Length + fraction.Length == 0 || fraction.ContainsAnyExceptInRange('0', '9') || !IsWhole(whole)) return Unreadable;
        if (fraction.Length > 2 && fraction[2..].ContainsAnyExcept('0')) return TooPrecise;

        try
        {
            checked
            {
                long total = 0;
                foreach (var c in whole)
                {
                    if (c != ',') total = total * 10 + (c - '0');
                }

                for (var i = 0; i < 2; i++) total = total * 10 + (i < fraction.Length ? fraction[i] - '0' : 0);
                cents = total;
                return null;
            }
        }
        catch (OverflowException)
        {
            return TooLarge;
        }
    }

    /// <summary>Digits, with commas only between thousands: "1,23" may be a decimal comma, so it isn't guessed at.</summary>
    private static bool IsWhole(ReadOnlySpan<char> text)
    {
        var grouped = text.Contains(',');
        for (var i = 0; i < text.Length; i++)
        {
            var isComma = grouped && i > 0 && (text.Length - i) % 4 == 0;
            if (isComma ? text[i] != ',' : !char.IsAsciiDigit(text[i])) return false;
        }

        return !grouped || text.Length > 4;
    }

    private static bool TryTrimEnd(ref ReadOnlySpan<char> text, string suffix)
    {
        if (!text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
        text = text[..^suffix.Length].TrimEnd();
        return true;
    }

    private static bool TryTrimStart(ref ReadOnlySpan<char> text, string prefix)
    {
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        text = text[prefix.Length..];
        return true;
    }
}
