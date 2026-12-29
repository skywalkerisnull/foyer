using Foyer.Host.Components;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>
/// Which of Settings' pages each thing on them is on: what's for oneself, what every app uses, the apps, and each app's own. The rest of Foyer needn't know: it links to <see cref="To"/>,
/// which goes on to wherever that is.
/// </summary>
internal static class SettingsPlace
{
    public const string Yours = "/settings", Shared = "/settings/shared", Apps = "/settings/apps", Models = "models", Weather = "weather";

    public static string App(string part) => $"{Apps}/{Uri.EscapeDataString(part)}";

    /// <summary>Where a row can be reached from anywhere, however these pages are laid out.</summary>
    public static string To(string id) => "/settings/at/" + Uri.EscapeDataString(id);

    /// <summary>A page, at one row. It's said twice: a browser without JavaScript goes by what's after the #, which htmx is never told.</summary>
    public static string At(string page, string id) => $"{page}?at={Uri.EscapeDataString(id)}#{Uri.EscapeDataString(id)}";

    /// <summary>The part whose own choices begin there, on one's own page.</summary>
    public static string OwnOf(string part) => "yours-of-" + part;

    /// <param name="id">As it is on the page: a setting's, one subject's row under it, someone's own, an app's, or a part of the models.</param>
    /// <param name="adult">False for a child, who has only their own.</param>
    /// <param name="runs">Whether they're one who runs Foyer: nobody else is told what's only theirs.</param>
    /// <returns>Null when nothing is called that.</returns>
    public static (string Page, string Id)? Of(string id, ModuleSet modules, bool adult, bool runs)
    {
        if (id.StartsWith(OwnOf(""), StringComparison.Ordinal)) return (Yours, id);
        if (id.StartsWith(YourSettingRow.IdOf(""), StringComparison.Ordinal)) return Find(id[YourSettingRow.IdOf("").Length..], modules) is null ? null : (Yours, id);
        if (Find(id, modules) is { } found)
        {
            if (NotificationSettings.KindOf(found.Setting.Id) is not null) return ("/notifications", "");
            if (!adult) return (Yours, YourSettingRow.IdOf(found.Setting.Id));
            if (SettingRules.Holds(found.Setting, From.Household)) return (found.Part == ModuleSet.Home ? Shared : App(found.Part), id);
            return runs ? (RunningLook.Page, found.Setting.Id) : null;
        }

        if (!adult) return null;
        if (id.StartsWith("part-", StringComparison.Ordinal)) return modules.Known.Any(m => id == "part-" + m.Id) ? (Apps, id) : null;
        return id == Weather ? (Shared, id) : id == Models || ModelIds.Any(i => id.StartsWith(i, StringComparison.Ordinal)) ? (Shared, id) : null;
    }

    private static readonly string[] ModelIds = ["models-", "model-", "agree-"];

    /// <summary>A subject's row is called by its setting's id and its own, with a hyphen between, and no setting has one in its id.</summary>
    private static (string Part, Foyer.Setting Setting)? Find(string id, ModuleSet modules) =>
        modules.Settings.Where(s => s.Setting.Id == id || id.StartsWith(s.Setting.Id + "-", StringComparison.Ordinal)).Select(s => ((string, Foyer.Setting)?)(s.Part, s.Setting)).FirstOrDefault();
}
