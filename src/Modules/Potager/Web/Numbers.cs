using System.Globalization;

namespace Potager.Web;

/// <summary>Numbers in boxes. Zero is an empty box, and what isn't a number is sent on as one no rule allows, so the API says what's wrong with it.</summary>
internal static class Numbers
{
    public static string? Box(int n) => n == 0 ? null : n.ToString(CultureInfo.InvariantCulture);

    public static int Read(string? box) => string.IsNullOrWhiteSpace(box) ? 0 : int.TryParse(box.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : -1;

    public static double Amount(string? box) => double.TryParse(box?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
