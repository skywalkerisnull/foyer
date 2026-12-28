namespace Potager.Rules;

/// <summary>What homes would sensibly have otherwise about when to plant (docs/adr/0019).</summary>
public static class GardenSettings
{
    private const string Section = "Potager:", Group = "When to plant";

    public static readonly Setting<int> SowSoon = Setting.Number("potager.sow_soon", Section + nameof(SowSoon), "How far ahead is soon, in days",
        "What can be sown within this is shown as coming up, and its seeds are on the list to buy.", 42, 7, 90) with { Group = Group, Needs = PotagerPolicies.Plan };

    /// <summary>The sources in its own notes say three or four.</summary>
    public static readonly Setting<int> RotationRest = Setting.Number("potager.rotation_rest", Section + nameof(RotationRest), "How long a bed rests from a family, in years",
        "Before the same family of plants is suggested there again.", 3, 3, 4) with { Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> FrostBelow = Setting.Number("potager.frost_below", Section + nameof(FrostBelow), "Frost is likely below, in degrees",
        "By the forecast's coldest for the night. Have it higher if the garden is in a hollow and gets frost when the town doesn't.", PlantingAdvice.FrostBelow, 0, 6) with { Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> FrostAhead = Setting.Number("potager.frost_ahead", Section + nameof(FrostAhead), "How far ahead to look for frost, in days",
        "One forecast within this holds back planting what it would harm. The forecast goes no further.", 7, 1, 7) with { Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> TrayWeeks = Setting.Number("potager.tray_weeks", Section + nameof(TrayWeeks), "How long seedlings stay in trays, in weeks",
        "Until then a frost warning says to bring them in, and after that to cover what's tender.", 6, 2, 16) with { Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<DayOfWeek> PlantingDay = Setting.Weekday("potager.planting_day", Section + nameof(PlantingDay), "The day to hear what can go in",
        "Once a week, when there's something new. Each person chooses the time.", DayOfWeek.Saturday) with { Group = Group, Needs = PotagerPolicies.Plan };

    public static IReadOnlyList<Setting> All { get; } = [SowSoon, RotationRest, FrostBelow, FrostAhead, TrayWeeks, PlantingDay];
}
