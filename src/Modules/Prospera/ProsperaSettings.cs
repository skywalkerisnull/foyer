using Prospera.Server.Auth;
using Prospera.Server.Transactions;

namespace Prospera.Server;

/// <summary>
/// What a home, a person, a screen or whoever runs Foyer may set of Prospera (ADR-0019). Read them each time, never into a constant, and give the value to the pure rules.
/// Not here, as they aren't anyone's to choose: tax and super figures, how cents are rounded, and what a saved record means.
/// </summary>
internal static partial class ProsperaSettings
{
    private const string Calendar = "Calendar", Budgets = "Budgets", Recurring = "Bills and income", Reminders = "Bill reminders", Forecasts = "Forecasts and What if", Transfers = "Transfers", Importing = "Importing", Accounts = "Accounts and shares", Lists = "Lists", Assistants = "Assistants",
        Running = "Limits";

    // Made when it's first asked for: the parts of a class in several files are begun in no order one can go by.
    private static IReadOnlyList<Setting>? all;
    public static IReadOnlyList<Setting> All => all ??= [.. TransferSettings.All, .. Planning, .. Records, .. CalendarKinds.Select(k => k.Shown)];

    /// <summary>What it is until somebody says otherwise.</summary>
    public static T Usually<T>(this Setting<T> setting) => setting.Of(setting.Usual);

    /// <summary>For whoever is asking on what they're asking with; the home's where nobody is.</summary>
    public static T Get<T>(this ISettings settings, Setting<T> setting, HttpContext? http) => settings.Get(setting, http is null ? Whom.Home : Whom.Asking(http));

    // The home's, by whoever may change Prospera.
    private static Setting<T> Homes<T>(Setting<T> setting) => setting with { Needs = ProsperaPolicies.Change };
    // And a person's own.
    private static Setting<T> Own<T>(Setting<T> setting) => Homes(setting) with { Lowest = SettingLevel.Person };
    // And a screen's.
    private static Setting<T> Screens<T>(Setting<T> setting) => Homes(setting) with { Lowest = SettingLevel.Device };
    // Nobody's but a person's own: what their calendar shows.
    private static Setting<bool> Shows(string id, string title, string description, bool on) => Setting.Flag(id, null, title, description, on) with { Highest = SettingLevel.Person, Lowest = SettingLevel.Person, Group = Calendar };
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = Running };
}
