namespace Potager.Rules;

/// <summary>What homes would sensibly have otherwise about when to plant (docs/adr/0019).</summary>
public static class GardenSettings
{
    private const string Section = "Potager:", Group = "When to plant", Supports = "Supports and shade", Spraying = "Spraying";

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

    public const string Off = "off", Today = "today", Midwinter = "midwinter";

    public static readonly Setting<string> ShadeDay = Setting.Choice("potager.shade_day", Section + nameof(ShadeDay), "Shade on the map", "Where what's climbing throws its shadow at midday. It's longest on the shortest day.", Today,
        [(Off, "Not shown"), (Today, "As it is today"), (Midwinter, "At midwinter")]) with { Group = Supports, Needs = PotagerPolicies.Plan, Feature = Switches.Map };

    /// <summary>Ours, and not a source's: ties and stakes differ, and so do gardens.</summary>
    public static readonly Setting<int> WindKmh = Setting.Number("potager.wind_kmh", Section + nameof(WindKmh), "Wind is strong from, in km/h",
        "By the forecast's gusts, when something's climbing.", 60, 30, 120) with { Group = Supports, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> WindAhead = Setting.Number("potager.wind_ahead", Section + nameof(WindAhead), "How far ahead to look for wind, in hours",
        "Long enough to tie things up in daylight.", 24, 6, 72) with { Group = Supports, Needs = PotagerPolicies.Plan };

    /// <summary>Never more than the sources in docs/potager/spraying.md say.</summary>
    public static readonly Setting<int> SprayWind = Setting.Number("potager.spray_wind", Section + nameof(SprayWind), "The most wind to spray in, in km/h",
        "By the forecast. Departments of agriculture say no more than 15.", SprayRules.WindMost, 8, SprayRules.WindMost) with { Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    /// <summary>Ours: no figure for gusts was found.</summary>
    public static readonly Setting<int> SprayGust = Setting.Number("potager.spray_gust", Section + nameof(SprayGust), "The strongest gusts to spray in, in km/h",
        "By the forecast. This is Foyer's own number: go lower if the garden is open or neighbours are close.", 20, 15, 30) with { Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    /// <summary>Ours: the longest that was read on a home garden's label.</summary>
    public static readonly Setting<int> SprayRainFree = Setting.Number("potager.spray_rain_free", Section + nameof(SprayRainFree), "Hours without rain after spraying",
        "For when the label doesn't say. This is Foyer's own number.", 24, 6, 48) with { Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    public static readonly Setting<int> SprayAgain = Setting.Number("potager.spray_again", Section + nameof(SprayAgain), "How soon to be reminded to spray again, in days",
        "Before the label allows it, for what has days before spraying again. It's in Jobs, and never a notification.", 2, 0, 7) with { Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    public static IReadOnlyList<Setting> All { get; } = [SowSoon, RotationRest, FrostBelow, FrostAhead, TrayWeeks, PlantingDay, ShadeDay, WindKmh, WindAhead, SprayWind, SprayGust, SprayRainFree, SprayAgain];
}
