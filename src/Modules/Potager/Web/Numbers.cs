using System.Globalization;
using System.Text.RegularExpressions;

namespace Potager.Web;

/// <summary>Numbers in boxes. Zero is an empty box, and what isn't a number is sent on as one no rule allows, so the API says what's wrong with it.</summary>
internal static partial class Numbers
{
    public static string? Box(int n) => n == 0 ? null : n.ToString(CultureInfo.InvariantCulture);

    public static int Read(string? box) => string.IsNullOrWhiteSpace(box) ? 0 : int.TryParse(box.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : -1;

    /// <summary>"1,500" is fifteen hundred and "1,5" is one and a half: three digits after every comma are thousands. What could be either way round isn't guessed at.</summary>
    public static double Amount(string? box)
    {
        var said = box?.Trim() ?? "";
        said = Thousands().IsMatch(said) ? said.Replace(",", "", StringComparison.Ordinal) : said.Contains('.') ? said : said.Replace(',', '.');
        return double.TryParse(said, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    /// <summary>Metres in a box, as centimetres: null when it's empty, and -1 for what isn't a length, which no rule allows.</summary>
    public static int? Cm(string? box) => string.IsNullOrWhiteSpace(box) ? null : Amount(box) is > 0 and < 10_000 and var m ? (int)Math.Round(m * 100, MidpointRounding.AwayFromZero) : Zero().IsMatch(box.Trim()) ? 0 : -1;
    /// <summary>
    /// A bed's side, to the nearest centimetre: "1.665", "166.5", "1665 mm" and "1.665 m" are all 167. With no unit, 20 or more is centimetres and 1,000 or more is millimetres,
    /// as a maker's leaflet has it: nobody's bed is 20 metres by accident.
    /// </summary>
    public static int? Size(string? box)
    {
        var said = box?.Trim().ToLowerInvariant() ?? "";
        var unit = said.EndsWith("mm", StringComparison.Ordinal) ? 1000 : said.EndsWith("cm", StringComparison.Ordinal) ? 100 : said.EndsWith('m') ? 1 : 0;
        said = said.TrimEnd('m', 'c', ' ');
        if (said.Length == 0) return unit == 0 ? null : -1;
        if (Amount(said) is not (> 0 and < 100_000 and var n)) return Zero().IsMatch(said) ? 0 : -1;
        return (int)Math.Round((decimal)n * 100 / (unit > 0 ? unit : n >= 1000 ? 1000 : n >= 20 ? 100 : 1), MidpointRounding.AwayFromZero);
    }

    /// <summary>What's typed, or the estimate when that's asked for instead.</summary>
    public static int Litres(string? box, bool guess, int width, int length, bool round) => guess && string.IsNullOrWhiteSpace(box) ? Rules.Planters.About(width, length, round) ?? 0 : Read(box);

    public static string Metres(int cm) => (cm / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^0*([.,]0*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Zero();

    [GeneratedRegex(@"^[1-9]\d*(,\d{3})+(\.\d*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Thousands();
}
