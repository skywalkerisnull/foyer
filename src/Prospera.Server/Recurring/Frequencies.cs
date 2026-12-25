using Prospera.Forecasting;
using Wire = Prospera.Contracts.V1.Frequency;

namespace Prospera.Server.Recurring;

/// <summary>Frequencies as the API writes them, and as schedules use them. The two have the same names.</summary>
internal static class Frequencies
{
    /// <summary>Null when it wasn't given or isn't one.</summary>
    public static Frequency? FromProto(Wire value) => Enum.TryParse<Frequency>(value.ToString(), out var frequency) && Enum.IsDefined(frequency) ? frequency : null;

    public static Wire ToProto(this Frequency value) => Enum.Parse<Wire>(value.ToString());
}
