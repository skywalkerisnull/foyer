using Prospera.Forecasting;
using Wire = Prospera.Contracts.V1.Frequency;

namespace Prospera.Server.Recurring;

/// <summary>Frequencies as the API writes them, and as schedules use them. The two have the same names.</summary>
internal static class Frequencies
{
    /// <summary>Null when it wasn't given or isn't one.</summary>
    public static Frequency? FromProto(Wire value) => Enum.TryParse<Frequency>(value.ToString(), out var frequency) && Enum.IsDefined(frequency) ? frequency : null;

    /// <summary>Whether it comes quarterly or less often, so that its next date is easily forgotten.</summary>
    public static bool IsSeldom(this Frequency value) => value is Frequency.Quarterly or Frequency.HalfYearly or Frequency.Yearly;

    /// <summary>As the change record shows it.</summary>
    public static string Words(this Frequency value) => value switch
    {
        Frequency.FourWeekly => "Every four weeks",
        Frequency.HalfYearly => "Half-yearly",
        _ => value.ToString(),
    };

    public static Wire ToProto(this Frequency value) => Enum.Parse<Wire>(value.ToString());
}
