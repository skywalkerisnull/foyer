using System.Globalization;

namespace Prospera.Forecasting;

internal static class Dollars
{
    /// <summary>An amount for a warning's words, such as $2,782.93; the same on every machine.</summary>
    public static string Text(long cents) =>
        string.Create(CultureInfo.InvariantCulture, $"{(cents < 0 ? "-" : "")}${Math.Abs(cents / 100):N0}.{Math.Abs(cents % 100):00}");
}
