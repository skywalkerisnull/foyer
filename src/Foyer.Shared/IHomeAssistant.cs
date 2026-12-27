namespace Foyer;

/// <summary>One thing in the house as Home Assistant has it: "sensor.garden_temperature", "18.5".</summary>
public sealed record HouseState(string Entity, string State, string? Unit, DateTimeOffset ChangedAt);

/// <summary>
/// The house's Home Assistant, from any part, wherever it runs. Nothing may depend on it: not connected and not answering look the
/// same, and what's shown or done without it is whole.
/// </summary>
public interface IHomeAssistant
{
    /// <summary>Whether one is connected, for offering what needs it.</summary>
    Task<bool> IsConnectedAsync(CancellationToken ct = default);

    /// <summary>How something is now; null when that can't be said.</summary>
    Task<HouseState?> StateAsync(string entity, CancellationToken ct = default);

    /// <summary>
    /// Tells it something has happened, for the household's own automations: the event <c>foyer_{what}</c>, "foyer_timer_done". Nothing private: anyone
    /// with the run of Home Assistant sees it. Returns whether it heard.
    /// </summary>
    Task<bool> TellAsync(string what, IReadOnlyDictionary<string, string> about, CancellationToken ct = default);
}
