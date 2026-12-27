using System.Globalization;
using System.Text.RegularExpressions;

namespace Prospera.Server.Web;

/// <summary>Money as people read and type it. It is cents everywhere else.</summary>
internal static partial class MoneyText
{
    /// <summary>A true minus sign, as wide as a plus.</summary>
    private const char Minus = '\u2212';

    /// <summary><c>$1,234.50</c> and <c>−$45.00</c>; with <paramref name="plus"/>, money in is <c>+$120.00</c>.</summary>
    public static string Format(long cents, bool plus = false)
    {
        var size = cents < 0 ? (ulong)-(cents + 1) + 1 : (ulong)cents;
        var sign = cents < 0 ? Minus.ToString() : plus && cents > 0 ? "+" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}${size / 100:N0}.{size % 100:00}");
    }

    /// <summary>To the dollar, for estimates: <c>$1,235</c>.</summary>
    public static string Dollars(long cents)
    {
        var dollars = ((cents < 0 ? (ulong)-(cents + 1) + 1 : (ulong)cents) + 50) / 100;
        return string.Create(CultureInfo.InvariantCulture, $"{(cents < 0 && dollars > 0 ? Minus.ToString() : "")}${dollars:N0}");
    }

    /// <summary>For an input's value: <c>1,234.50</c> and <c>-45.00</c>, which <see cref="TryParse"/> reads back.</summary>
    public static string ForInput(long cents) => Format(cents).Replace("$", "", StringComparison.Ordinal).Replace(Minus, '-');

    /// <summary>Reads dollars and up to two decimals, with or without a sign, <c>$</c> and commas. False for anything else.</summary>
    public static bool TryParse(string? text, out long cents)
    {
        cents = 0;
        var match = Typed().Match(text ?? "");
        if (!match.Success) return false;
        var digits = match.Groups["dollars"].Value.Replace(",", "", StringComparison.Ordinal) + match.Groups["cents"].Value.PadRight(2, '0');
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var size)) return false;
        cents = match.Groups["sign"].Value is "-" or "\u2212" ? -size : size;
        return true;
    }

    [GeneratedRegex(@"^\s*(?<sign>[-+\u2212]?)\s*\$?\s*(?<dollars>[0-9]{1,3}(,[0-9]{3})+|[0-9]+)(\.(?<cents>[0-9]{1,2}))?\s*$", RegexOptions.ExplicitCapture)]
    private static partial Regex Typed();
}
