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

    [GeneratedRegex(@"^[1-9]\d*(,\d{3})+(\.\d*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Thousands();
}
