using System.Globalization;
using System.Text.RegularExpressions;

namespace Potager.Rules;

/// <summary>A size someone wrote before beds were measured: "2.4 by 1.2 m", "40 cm pot". Only ever offered for them to check.</summary>
public static partial class SizeWords
{
    /// <returns>Centimetres. Only a width when that's all it says. Null when it can't be read.</returns>
    public static (int Width, int? Length)? Read(string words)
    {
        ArgumentNullException.ThrowIfNull(words);
        // "1,200 mm" is a thousand and more to some and one and a bit to others, and half of it is neither.
        if (Parted().IsMatch(words)) return null;
        if (Both().Match(words) is { Success: true } both)
        {
            var second = both.Groups["u2"].Value;
            return (Cm(both.Groups["a"].Value, both.Groups["u1"] is { Success: true } first ? first.Value : second), Cm(both.Groups["b"].Value, second)) is ({ } w, { } l) ? (w, l) : null;
        }

        return One().Matches(words) is [var one] && Cm(one.Groups["a"].Value, one.Groups["u2"].Value) is { } across ? (across, null) : null;
    }

    private static int? Cm(string number, string unit)
    {
        var cm = decimal.Parse(number, CultureInfo.InvariantCulture) * (unit.StartsWith("mm", StringComparison.OrdinalIgnoreCase) || unit.StartsWith("milli", StringComparison.OrdinalIgnoreCase) ? 0.1m : unit.StartsWith('c') || unit.StartsWith('C') ? 1 : 100);
        return cm is >= MapGeometry.LeastBed and <= MapGeometry.MostBed ? (int)Math.Round(cm) : null;
    }

    [GeneratedRegex(@"\d[,\s]\s*\d", RegexOptions.CultureInvariant)]
    private static partial Regex Parted();

    private const string Number = @"\d{1,4}(\.\d{1,3})?", Unit = @"(mm|cm|m|(milli|centi)?met(re|er)s?)\b";

    [GeneratedRegex($@"(?<![\d.])(?<a>{Number})\s*(?<u1>{Unit})?\s*(by|x|×)\s*(?<b>{Number})\s*(?<u2>{Unit})", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant)]
    private static partial Regex Both();

    [GeneratedRegex($@"(?<![\d.])(?<a>{Number})\s*(?<u2>{Unit})", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant)]
    private static partial Regex One();
}
