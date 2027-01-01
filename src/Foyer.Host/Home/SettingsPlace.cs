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
    /// <param name="closed">The apps that are off, or that aren't open to them.</param>
    /// <returns>Null when nothing is called that. One of an app's that isn't there, or that they may not know of, is on the app's page, which says it isn't.</returns>
    public static (string Page, string Id)? Of(string id, ModuleSet modules, bool adult, bool runs, IReadOnlySet<string>? closed = null)
    {
        // Before anything is looked up: nothing of an app that's closed to them may be told from what there isn't.
        var its = modules.Known.FirstOrDefault(m => id.StartsWith(m.Id + ".", StringComparison.Ordinal))?.Id;
        if (its is not null && !modules.IsInstalled(its)) return null;
        if (its is not null && closed?.Contains(its) == true) return adult ? (App(its), id) : (Yours, YourSettingRow.IdOf(id));
        if (id.StartsWith(OwnOf(""), StringComparison.Ordinal)) return (Yours, id);
        if (id.StartsWith(YourSettingRow.IdOf(""), StringComparison.Ordinal)) return Find(id[YourSettingRow.IdOf("").Length..], modules) is null ? null : (Yours, id);
        if (Find(id, modules) is { } found)
        {
            if (NotificationSettings.KindOf(found.Setting.Id) is not null) return ("/notifications", "");
            // A child has only their own, and one that's nobody's but each person's is on one's own page for an adult too.
            if (!adult || (SettingRules.Holds(found.Setting, From.Person) && !SettingRules.Holds(found.Setting, From.Household))) return (Yours, YourSettingRow.IdOf(found.Setting.Id));
            if (SettingRules.Holds(found.Setting, From.Household)) return (found.Part == ModuleSet.Home ? Shared : App(found.Part), id);
            if (runs) return (RunningLook.Page, found.Setting.Id);
        }

        // An app that's named has its page, whether or not it has such a setting: where somebody is sent doesn't say what an app they aren't in has.
        if (its is not null) return adult ? (App(its), id) : (Yours, YourSettingRow.IdOf(id));
        if (!adult) return null;
        if (id.StartsWith("part-", StringComparison.Ordinal)) return modules.Known.Any(m => id == "part-" + m.Id) ? (Apps, id) : null;
        return id == Weather || IsOfModels(id) ? (Shared, id) : null;
    }

    /// <summary>Whether it's a row of Lumen and AI.</summary>
    public static bool IsOfModels(string? id) => id is not null && (id == Models || ModelIds.Any(i => id.StartsWith(i, StringComparison.Ordinal)));
    private static readonly string[] ModelIds = ["models-", "model-", "agree-"];

    /// <summary>A subject's row is called by its setting's id and its own, with a hyphen between, and no setting has one in its id.</summary>
    private static (string Part, Foyer.Setting Setting)? Find(string id, ModuleSet modules) =>
        modules.Settings.Where(s => s.Setting.Id == id || id.StartsWith(s.Setting.Id + "-", StringComparison.Ordinal)).Select(s => ((string, Foyer.Setting)?)(s.Part, s.Setting)).FirstOrDefault();
}
