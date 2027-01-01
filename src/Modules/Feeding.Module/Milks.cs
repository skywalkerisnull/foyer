namespace Feeding.Module;

/// <summary>The milks a feed may be of, by the names their ticks are sent under, and which are offered.</summary>
public static class Milks
{
    public const string Breast = "breast", Expressed = "ebm", Formula = "formula", Other = "other";

    /// <summary>In the order they're always said.</summary>
    public static readonly IReadOnlyList<(string Milk, string Name, string Switch)> All =
        [(Breast, "Breast", Switches.Breast), (Expressed, "Expressed", Switches.Expressed), (Formula, "Formula", Switches.Formula), (Other, "Other milk", Switches.OtherMilk)];

    /// <summary>When advice about cow's milk as the main drink is said: until the first birthday, and not where there's no date of birth to go by.</summary>
    public static bool UnderOne(DateOnly? born, DateOnly today) => born is { } day && day.AddYears(1) > today;

    /// <summary>With every one off it's breast and expressed: stopping feeds altogether is what the Feeds switch is for.</summary>
    public static IReadOnlyList<string> Offered(Used on)
    {
        var some = All.Where(m => on[m.Switch]).Select(m => m.Milk).ToList();
        return some.Count > 0 ? some : [Breast, Expressed];
    }
}
