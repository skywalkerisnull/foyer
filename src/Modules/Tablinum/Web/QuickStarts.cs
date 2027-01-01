namespace Tablinum.Web;

/// <summary>
/// Jobs most homes have, to start from by choice: only a name and ordinary settings, all to be changed before it's saved. How often is filled in only where a body responsible for it says so, each read
/// on the day beside it; otherwise it's left for the person. None of it is the law, which differs by state.
/// </summary>
/// <param name="Count">How many months, or null when nobody responsible gives a figure that suits every home.</param>
/// <param name="Says">Who gives the figure, and what goes with it.</param>
internal sealed record QuickStart(string Key, string Name, int? Count = null, string? Says = null, string? Source = null)
{
    // Read 1 January 2027. The state of Western Australia's page agrees on all three: https://www.wa.gov.au/government/announcements/it-your-smoke-alarms-10-year-anniversary
    private const string SmokeAlarms = "https://esa.act.gov.au/be-emergency-ready/smoke-alarms";
    // Read 1 January 2027.
    private const string Termites = "https://www.qbcc.qld.gov.au/home-maintenance/protecting-against-termites";

    public static IReadOnlyList<QuickStart> All { get; } =
    [
        new("pests", "Pest control"),
        new("alarm-test", "Test the smoke alarms", 1, "The ACT Emergency Services Agency says every month.", SmokeAlarms),
        new("alarm-batteries", "Change smoke alarm batteries", 12, "The ACT Emergency Services Agency says every year, for alarms whose battery can be changed.", SmokeAlarms),
        new("alarm-replace", "Replace the smoke alarms", 120, "The ACT Emergency Services Agency says every 10 years, or sooner if the maker does. The date is on the alarm.", SmokeAlarms),
        new("gutters", "Clean the gutters"),
        new("aircon", "Service the air conditioner"),
        new("termites", "Termite inspection", 12, "The Queensland Building and Construction Commission says every year, and more often where there's more risk.", Termites),
    ];
}
