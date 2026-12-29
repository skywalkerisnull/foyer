using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>
/// The order of the parts for someone some of them are closed to: those aren't named, in its value, its choices or its history, and stay where they were when it's changed (ADR-0013). Any other setting is as it is.
/// </summary>
internal static class OrderSeen
{
    private static bool Names(Foyer.Setting setting, IReadOnlySet<string> closed) => closed.Count > 0 && setting.Kind == SettingKind.Order && setting.Id == ModuleSet.OrderId;

    /// <summary>With only the parts they may know of. Never handed to the reader, which goes by what was declared.</summary>
    public static Foyer.Setting Of(Foyer.Setting setting, IReadOnlySet<string> closed)
    {
        if (!Names(setting, closed)) return setting;
        var open = setting.Choices!.Where(c => !closed.Contains(c.Value)).ToList();
        return setting with { Choices = open, Usual = string.Join(',', open.Select(c => c.Value)) };
    }

    /// <summary>With fewer than two to put in order there's nothing to choose.</summary>
    public static bool Offered(Foyer.Setting setting, IReadOnlySet<string> closed) => !Names(setting, closed) || setting.Choices!.Count(c => !closed.Contains(c.Value)) > 1;

    public static string Value(Foyer.Setting setting, IReadOnlySet<string> closed, string value) => Names(setting, closed) ? Of(setting, closed).Read(value) ?? "" : value;

    /// <summary>What to keep of the order they gave: each part they weren't shown is where it is <paramref name="now"/>.</summary>
    public static string Kept(Foyer.Setting setting, IReadOnlySet<string> closed, string given, string now)
    {
        if (!Names(setting, closed)) return given;
        var theirs = new Queue<string>(Value(setting, closed, given).Split(','));
        return string.Join(',', (setting.Read(now) ?? setting.Usual).Split(',').Select(at => closed.Contains(at) ? at : theirs.Dequeue()));
    }
}
