namespace Prospera.Server.Forecasts;

/// <summary>How much of the machine forecasts may take (section "Prospera:Forecast"). Foyer's other parts are on it too.</summary>
public sealed class ForecastSettings
{
    public const string Section = "Prospera:Forecast";

    /// <summary>How many answers are remembered at most.</summary>
    public int Remembered { get; set; } = Infrastructure.HouseholdMemory.Most;

    /// <summary>How many megabytes they may take together.</summary>
    public int MemoryMegabytes { get; set; } = (int)(Infrastructure.HouseholdMemory.MostBytes / 1_000_000);

    /// <summary>How many processors work on forecasts at the same moment. Never more than there are.</summary>
    public int AtOnce { get; set; } = 2;
}
