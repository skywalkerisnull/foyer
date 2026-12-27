using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Yearly rates as people read and type them. They are basis points everywhere else.</summary>
internal static class RateText
{
    /// <summary><c>5.84%</c>, <c>−15%</c>.</summary>
    public static string Format(int basisPoints) => (basisPoints < 0 ? "\u2212" : "") + AccountText.Percent(Math.Abs(basisPoints)) + "%";

    /// <summary>For an input's value: <c>5.84</c>, <c>-15</c>.</summary>
    public static string ForInput(int basisPoints) => (basisPoints < 0 ? "-" : "") + AccountText.Percent(Math.Abs(basisPoints));

    /// <summary>Reads a percentage with up to two decimals, with or without a sign and <c>%</c>.</summary>
    public static bool TryParse(string? text, out int basisPoints)
    {
        basisPoints = 0;
        var typed = (text ?? "").Trim().TrimEnd('%');
        // Hundredths of a percent are to a percentage as cents are to dollars.
        if (typed.Contains('$', StringComparison.Ordinal) || !MoneyText.TryParse(typed, out var hundredths) || Math.Abs(hundredths) > 1_000_000) return false;
        basisPoints = (int)hundredths;
        return true;
    }

    /// <summary>The rate in force on a day: the latest that has started, or the first one, which also counts before its date.</summary>
    public static RateStep? On(IReadOnlyList<RateStep> rates, DateOnly day) => rates.LastOrDefault(r => r.From.ToDay() <= day) ?? rates.FirstOrDefault();
}
