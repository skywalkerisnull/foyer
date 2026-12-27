using System.Globalization;
using System.Text.RegularExpressions;

namespace Prospera.Server.Web;

/// <summary>Units and the price of one, as people read and type them. They are whole hundred-millionths and millionths everywhere else.</summary>
internal static partial class UnitText
{
    private const int UnitPlaces = 8, PricePlaces = 6;

    /// <summary><c>1,120.5</c>: to as many places as there are, no more.</summary>
    public static string Units(long unitsE8) => Write(unitsE8, UnitPlaces, 0);

    /// <summary><c>$98.765</c>: to the cent, or as many places as there are.</summary>
    public static string Price(long micros) => "$" + Write(micros, PricePlaces, 2);

    /// <summary>For an input's value, which <see cref="TryUnits"/> or <see cref="TryPrice"/> reads back.</summary>
    public static string UnitsForInput(long unitsE8) => Units(unitsE8).Replace(",", "", StringComparison.Ordinal);

    /// <inheritdoc cref="UnitsForInput"/>
    public static string PriceForInput(long micros) => Write(micros, PricePlaces, 2).Replace(",", "", StringComparison.Ordinal);

    /// <summary>Reads a number of units with up to eight places. False for anything else, one below zero included.</summary>
    public static bool TryUnits(string? text, out long unitsE8) => TryRead(text, UnitPlaces, out unitsE8);

    /// <summary>Reads dollars with up to six places, with or without <c>$</c>. False for anything else, one below zero included.</summary>
    public static bool TryPrice(string? text, out long micros) => TryRead((text ?? "").Trim().TrimStart('$'), PricePlaces, out micros);

    private static string Write(long value, int places, int least)
    {
        var digits = Int128.Abs(value).ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        var part = digits[^places..].TrimEnd('0').PadRight(least, '0');
        var whole = ulong.Parse(digits[..^places], CultureInfo.InvariantCulture).ToString("N0", CultureInfo.InvariantCulture);
        return (value < 0 ? "\u2212" : "") + whole + (part.Length == 0 ? "" : "." + part);
    }

    private static bool TryRead(string? text, int places, out long value)
    {
        value = 0;
        var match = Typed().Match(text ?? "");
        if (!match.Success || match.Groups["part"].Length > places) return false;
        var digits = match.Groups["whole"].Value.Replace(",", "", StringComparison.Ordinal) + match.Groups["part"].Value.PadRight(places, '0');
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    [GeneratedRegex(@"^\s*(?<whole>[0-9]{1,3}(,[0-9]{3})+|[0-9]+)(\.(?<part>[0-9]+))?\s*$", RegexOptions.ExplicitCapture)]
    private static partial Regex Typed();
}
