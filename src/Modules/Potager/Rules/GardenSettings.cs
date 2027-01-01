namespace Potager.Rules;

/// <summary>What homes would sensibly have otherwise about the garden (docs/adr/0019).</summary>
public static class GardenSettings
{
    private const string Section = "Potager:", Group = "When to plant", Supports = "Supports and shade", Spraying = "Spraying", Telling = "Being told when to spray", Water = "Wicking boxes", Jobs = "Jobs and harvests",
        Chores = "Your own chores", OnMap = "The map", Running = "Running";

    public static readonly Setting<int> SowSoon = Setting.Number("potager.sow_soon", Section + nameof(SowSoon), "How far ahead to look for what to sow",
        "What can be sown within this is shown as coming up, and its seeds are on the list to buy.", 42, 7, 90) with { Measure = "days", Group = Group, Needs = PotagerPolicies.Plan };

    /// <summary>Gardeners rest a bed three years or four.</summary>
    public static readonly Setting<int> RotationRest = Setting.Number("potager.rotation_rest", Section + nameof(RotationRest), "How long a bed rests from a plant family",
        "Before the same family of plants is suggested there again.", 3, 3, 4) with { Measure = "years", Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> FrostBelow = Setting.Number("potager.frost_below", Section + nameof(FrostBelow), "Frost is likely below",
        "By the forecast's coldest for the night. Have it higher if the garden is in a hollow and gets frost when the town doesn't.", PlantingAdvice.FrostBelow, 0, 6) with { Measure = "degrees", Group = Group, Everyday = true, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> FrostAhead = Setting.Number("potager.frost_ahead", Section + nameof(FrostAhead), "How far ahead to look for frost",
        "One forecast within this holds back planting what it would harm. The forecast goes no further.", 7, 1, 7) with { Measure = "days", Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> TrayWeeks = Setting.Number("potager.tray_weeks", Section + nameof(TrayWeeks), "How long seedlings stay in trays",
        "Until then a frost warning says to bring them in, and after that to cover what's tender.", 6, 2, 16) with { Measure = "weeks", Group = Group, Needs = PotagerPolicies.Plan };

    public static readonly Setting<DayOfWeek> PlantingDay = Setting.Weekday("potager.planting_day", Section + nameof(PlantingDay), "Day to hear what can be planted",
        "Once a week, when there's something new. Each person chooses the time.", DayOfWeek.Saturday) with { Group = Group, Everyday = true, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> LastWeeks = Homes(Setting.Number("potager.last_weeks", Section + nameof(LastWeeks), "It's the last weeks to plant something from",
        "Before its months are over. Then it's among the jobs that press.", SowingWindow.LastWeeks, 7, 42)) with { Measure = "days", Group = Group };

    public static readonly Setting<int> UseThisSeason = Homes(Setting.Number("potager.use_this_season", Section + nameof(UseThisSeason), "Seed is to be used soon within",
        "Of when it's too old, by its packet or by how long its kind keeps.", SeedRules.UseWithin, 3, 24)) with { Measure = "months", Group = Group, Feature = Switches.Seeds };

    /// <summary>Never less than the quarter that box makers say to fill by: later than that would be too late.</summary>
    public static readonly Setting<int> LowMark = Homes(Setting.Number("potager.low_mark", Section + nameof(LowMark), "A wicking box is low from",
        "What's left of all it holds. Higher asks for it to be filled sooner.", (int)(100 * WaterWhen.Usual.Low), 25, 50)) with { Measure = "%", Group = Water, Everyday = true, Feature = Switches.Wicking };

    public static readonly Setting<int> FillSooner = Homes(Setting.Number("potager.fill_sooner", Section + nameof(FillSooner), "Ask to fill a box ahead of when it's low by",
        "At 0, it's asked on the day itself. Before a hot day that would leave it low, it's always at least a day ahead.", WaterWhen.Usual.Sooner, 0, 3)) with { Measure = "days", Group = Water, Feature = Switches.Wicking };

    /// <summary>Ours, and not a source's.</summary>
    public static readonly Setting<int> HotDay = Homes(Setting.Number("potager.hot_day", Section + nameof(HotDay), "A day is hot from",
        "By the forecast. A box that such a day would leave low is filled before it. Higher asks later. This is Foyer's own number.", (int)WaterWhen.Usual.HotFrom, 28, 42)) with { Measure = "degrees", Group = Water, Feature = Switches.Wicking };

    public static readonly Setting<int> LookAgain = Homes(Setting.Number("potager.look_again", Section + nameof(LookAgain), "After a harvest, look again in",
        "What's ready comes back to Jobs then, until it's finished. One whose label has to be checked first comes back within 7 days, whatever this is.", JobTimes.Usual.LookAgain, 1, 30)) with { Measure = "days", Group = Jobs, Everyday = true };

    public static readonly Setting<int> NearlyReady = Homes(Setting.Number("potager.nearly_ready", Section + nameof(NearlyReady), "Something is nearly ready from",
        "Before the day it could first be picked. It's in Jobs to be looked at.", JobTimes.Usual.NearlyReady, 1, 30)) with { Measure = "days", Group = Jobs };

    public static readonly Setting<int> ToPantryWithin = Homes(Setting.Number("potager.to_pantry_within", Section + nameof(ToPantryWithin), "A harvest can go in Mise's pantry for",
        "After it was picked. The pantry says what's ready in the garden now. One that's waiting for Mise already still has two weeks.", HarvestRules.PantryDays, 1, 60)) with { Measure = "days", Group = Jobs };

    public static readonly Setting<int> ListsShow = Everyones(Setting.Number("potager.lists_show", Section + nameof(ListsShow), "Garden jobs shown on Home", "The first of them. The rest are in Jobs.", 3, 1, 20)) with { Measure = "jobs" };

    public static readonly Setting<int> ListsPast = Everyones(Setting.Number("potager.lists_past", Section + nameof(ListsPast), "Finished plantings shown in the garden", "The latest first.", 8, 1, 20)) with { Measure = "plantings" };

    public static readonly Setting<int> MapSteps = Homes(Setting.Number("potager.map_steps", Section + nameof(MapSteps), "Things on the map move in steps of", "By the arrows, or dragged. What's made bigger or smaller by dragging goes by them too.", MapGeometry.Step, 1, 50)) with { Measure = "cm", Group = OnMap, Feature = Switches.Map };

    public static readonly Setting<string> MapTurn = Homes(Setting.Choice("potager.map_turn", Section + nameof(MapTurn), "Things on the map turn in steps of", "What's already turned otherwise stays as it is until it's turned again.", "15",
        [.. new[] { 5, 10, 15, 30, 45, 90 }.Select(d => ($"{d}", $"{d}°"))])) with { Group = OnMap, Feature = Switches.Map };

    public static readonly Setting<int> CopyGap = Homes(Setting.Number("potager.copy_gap", Section + nameof(CopyGap), "Leave between a bed and its copies", "When more beds like one are added beside it.", Copies.Gap, 0, 100)) with { Measure = "cm", Group = OnMap, Feature = Switches.Map };

    public static readonly Setting<int> MapUndo = Homes(Setting.Number("potager.map_undo", Section + nameof(MapUndo), "Changes to the map each person can undo", "The latest of them, one at a time. Lowered, everyone's older ones can't be undone any more. Copies added together can always be, just after.", 20, 5, 50)) with { Measure = "changes", Group = OnMap, Feature = Switches.Map };

    public static readonly Setting<int> MapUndoFor = Homes(Setting.Number("potager.map_undo_for", Section + nameof(MapUndoFor), "Changes to the map can be undone for", "After that a change stays. Lowered, everyone's older ones can't be undone any more.", 1, 1, 7)) with { Measure = "days", Group = OnMap, Feature = Switches.Map };

    public static readonly Setting<int> ForecastDays = Runs(Setting.Number("potager.forecast_days", Section + nameof(ForecastDays), "Days of forecast a wicking box goes by", "After them, it's worked out from what's usual for the month.", 16, 7, 16)) with { Measure = "days", Feature = Switches.Wicking };

    /// <summary>It's asked twice for a harvest, and a phone that's sending one waits eight seconds in all.</summary>
    public static readonly Setting<TimeSpan> PantryWait = Runs(Setting.Duration("potager.pantry_wait", Section + nameof(PantryWait), "Wait for Mise's pantry", "How long it has to answer each time it's asked. A harvest is saved either way.", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)));

    public static readonly Setting<TimeSpan> NoticesLook = Runs(Setting.Duration("potager.notices_look", Section + nameof(NoticesLook), "Look for the garden's notifications to send every", "More often tells people nearer the time they chose, and works the server harder.",
        TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10))) with { Takes = Takes.NextRound };

    public const string Off = "off", Today = "today", Midwinter = "midwinter";

    public static readonly Setting<string> ShadeDay = Setting.Choice("potager.shade_day", Section + nameof(ShadeDay), "Shade on the map", "Where what's climbing throws its shadow at midday. It's longest on the shortest day.", Today,
        [(Off, "Not shown"), (Today, "As it is today"), (Midwinter, "At midwinter")]) with { Group = Supports, Needs = PotagerPolicies.Plan, Feature = Switches.Map };

    /// <summary>Ours, and not a source's: ties and stakes differ, and so do gardens.</summary>
    public static readonly Setting<int> WindKmh = Setting.Number("potager.wind_kmh", Section + nameof(WindKmh), "Wind is strong from",
        "By the forecast's gusts, when something's climbing.", 60, 30, 120) with { Measure = "km/h", Group = Supports, Needs = PotagerPolicies.Plan };

    public static readonly Setting<int> WindAhead = Setting.Number("potager.wind_ahead", Section + nameof(WindAhead), "How far ahead to look for wind",
        "Long enough to tie things up in daylight.", 24, 6, 72) with { Measure = "hours", Group = Supports, Needs = PotagerPolicies.Plan };

    /// <summary>Never more than the figures in docs/potager/spraying.md.</summary>
    public static readonly Setting<int> SprayWind = Setting.Number("potager.spray_wind", Section + nameof(SprayWind), "The most wind to spray in",
        "By the forecast. Departments of agriculture say no more than 15.", SprayRules.WindMost, 8, SprayRules.WindMost) with { Measure = "km/h", Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    /// <summary>Ours: no figure for gusts was found.</summary>
    public static readonly Setting<int> SprayGust = Setting.Number("potager.spray_gust", Section + nameof(SprayGust), "The strongest gusts to spray in",
        "By the forecast. This is Foyer's own number: go lower if the garden is open or neighbours are close.", 20, 15, 30) with { Measure = "km/h", Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    /// <summary>Ours: the longest that was read on a home garden's label.</summary>
    public static readonly Setting<int> SprayRainFree = Setting.Number("potager.spray_rain_free", Section + nameof(SprayRainFree), "How long it must stay dry after spraying",
        "For when the label doesn't say. This is Foyer's own number.", 24, 6, 48) with { Measure = "hours", Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    public static readonly Setting<int> SprayAgain = Setting.Number("potager.spray_again", Section + nameof(SprayAgain), "How soon to be reminded to spray again",
        "Before the label allows it, for what has days before spraying again. It's in Jobs, and never a notification.", 2, 0, 7) with { Measure = "days", Group = Spraying, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };

    public static readonly Setting<int> SprayWaits = Tells(Setting.Number("potager.spray_waits", Section + nameof(SprayWaits), "Wait for a good time to spray for", "Once someone has pressed \"Tell me when\". Then it's forgotten, and can be asked again. What's been asked already keeps its day.", 14, 3, 30)) with { Measure = "days" };

    public static readonly Setting<int> SprayTellBefore = Tells(Setting.Number("potager.spray_tell_before", Section + nameof(SprayTellBefore), "A good time to spray is told of ahead by", "To whoever pressed \"Tell me when\".", SprayTelling.Usual.Before.Hours, 1, 6)) with { Measure = "hours" };

    /// <summary>The three never cross.</summary>
    public static readonly Setting<TimeOnly> SprayTellFrom = Tells(Setting.TimeOfDay("potager.spray_tell_from", Section + nameof(SprayTellFrom), "Earliest to be told of a good time to spray", "One that starts early is told of the evening before.", SprayTelling.Usual.From, new(4, 0), new(10, 0)));

    public static readonly Setting<TimeOnly> SprayTellEvening = Tells(Setting.TimeOfDay("potager.spray_tell_evening", Section + nameof(SprayTellEvening), "The next morning's good time to spray is told of from", "The evening before, for one that starts before noon.", SprayTelling.Usual.Evening, new(15, 0), new(19, 0)));

    public static readonly Setting<TimeOnly> SprayTellTo = Tells(Setting.TimeOfDay("potager.spray_tell_to", Section + nameof(SprayTellTo), "Latest to be told of a good time to spray", "Nobody's told from then until the morning, so nobody's woken for it.", SprayTelling.Usual.To, new(20, 0), new(23, 0)));

    /// <summary>Ours, all three: what's dry enough to mow depends on the lawn.</summary>
    public static readonly Setting<int> ChoreDry = Homes(Setting.Number("potager.chore_dry", Section + nameof(ChoreDry), "A day isn't dry with rain of",
        "By the forecast, for a chore that asks for a dry day. This is Foyer's own number.", 1, 1, 10)) with { Measure = "mm", Group = Chores };

    public static readonly Setting<int> ChoreRain = Homes(Setting.Number("potager.chore_rain", Section + nameof(ChoreRain), "Rain counts from",
        "For a chore to be done just before or after rain. This is Foyer's own number.", 5, 1, 30)) with { Measure = "mm", Group = Chores };

    public static readonly Setting<int> ChoreWind = Homes(Setting.Number("potager.chore_wind", Section + nameof(ChoreWind), "A day is windy with gusts of",
        "By the forecast, for a chore that asks for a still day. Spraying has its own, in its own hours. This is Foyer's own number.", 35, 15, 80)) with { Measure = "km/h", Group = Chores };

    public static IReadOnlyList<Setting> All { get; } = [SowSoon, RotationRest, FrostBelow, FrostAhead, TrayWeeks, PlantingDay, ShadeDay, WindKmh, WindAhead, SprayWind, SprayGust, SprayRainFree, SprayAgain, SprayWaits, SprayTellBefore, SprayTellFrom, SprayTellEvening, SprayTellTo,
        LastWeeks, UseThisSeason, LowMark, FillSooner, HotDay, ChoreDry, ChoreRain, ChoreWind, LookAgain, NearlyReady, ToPantryWithin, ListsShow, ListsPast, MapSteps, MapTurn, CopyGap, MapUndo, MapUndoFor, ForecastDays, PantryWait, NoticesLook];

    internal static JobTimes Times(this ISettings settings) => new(settings.Get(LookAgain), settings.Get(NearlyReady), settings.Get(LastWeeks));
    internal static WaterWhen Filling(this ISettings settings) => new(settings.Get(LowMark) / 100.0, settings.Get(FillSooner), settings.Get(HotDay));
    internal static int TurnStep(this ISettings settings) => int.Parse(settings.Get(MapTurn), System.Globalization.CultureInfo.InvariantCulture);

    internal static SprayTelling SprayHours(this ISettings settings) => new(settings.Get(SprayTellFrom), settings.Get(SprayTellTo), settings.Get(SprayTellEvening), TimeSpan.FromHours(settings.Get(SprayTellBefore)));

    private static Setting<T> Tells<T>(Setting<T> setting) => setting with { Group = Telling, Needs = PotagerPolicies.Spray, Feature = Switches.Spraying };
    private static Setting<T> Homes<T>(Setting<T> setting) => setting with { Needs = PotagerPolicies.Plan };
    private static Setting<T> Everyones<T>(Setting<T> setting) => setting with { Lowest = SettingLevel.Person, Children = true, Guests = true, Group = Jobs };
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = Running };
}
