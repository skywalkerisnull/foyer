using System.Globalization;
using Feeding.Models.Solids;
using Feeding.Module.Auth;
using Foyer;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module;

/// <summary>
/// What a home, a child, a person or whoever runs Foyer may set of Feeding (ADR-0019). Read them each time, never into a constant, through <see cref="Ways"/>.
/// Not here, as they're for safety: anything of a medicine's, when it's been long since a feed, a nappy or a sleep, how warm a room should be, how old a weight the formula guide may go by, and what a
/// reaction holds back. Nor how times and measures are written: Feeding has 24 hours and metric, as it always has.
/// </summary>
public static class FeedingSettings
{
    private const string Today = "Today and Home", Logging = "Logging", Foods = "Foods", Nights = "Sleep", Looking = "Looking back", Running = "Limits";

    // Today and Home

    // What's logged of the child. These are first, together.

    public static readonly Setting<string> FeedsLogged = EachChilds(Setting.Choice("feeding.feeds_logged", "Feeding:FeedsLogged", "How feeds are logged",
        "Full asks minutes, attachment and amounts. Basic asks which milk, how much if you know, and notes. With food puts milk on the food form instead of a feed button; it needs Solids on, and without it is as Basic.",
        Ways.Full, [(Ways.Full, "Full"), (Ways.Basic, "Basic"), (Ways.WithFood, "With food")])) with { Group = Today, Everyday = true, Feature = Module.Switches.Feeds };

    /// <summary>Not the switch of the same part, <see cref="Module.Switches.Nappies"/>, which hides past ones too: this only says what a new one asks, and whether there are new ones.</summary>
    public static readonly Setting<string> NappyLogging = EachChilds(Setting.Choice("feeding.nappy_logging", "Feeding:NappyLogging", "How nappies are logged",
        "Full asks size, bowels and colour. Basic asks only wet, poo and notes. Not logged any more offers no new ones, and past ones are still seen and can be changed. Turning Nappies off instead hides past ones too.",
        Ways.Full, [(Ways.Full, "Full"), (Ways.Basic, "Basic"), (Ways.NotLogged, "Not logged any more")])) with { Group = Today, Everyday = true, Feature = Module.Switches.Nappies };

    public static readonly Setting<string> ChildColour = Homes(Setting.Choice("feeding.child_colour", "Feeding:ChildColour", "Show each child's colour",
        "Washes their pages and forms with it, so whose it is can be seen at a glance. Never leaves the names.",
        Ways.ColourAlways, [(Ways.ColourAlways, "Always"), (Ways.ColourSeveral, "Only with more than one child"), (Ways.ColourNever, "Never")])) with { Group = Today };

    public static readonly Setting<IReadOnlyList<string>> QuickTiles = Own(Setting.Order("feeding.quick_tiles", "Feeding:QuickTiles", "Order of the baby's log buttons", "On Today, behind the plus, and the first six over each page.",
        [.. Web.Marks.ToLog.Select(k => (k.Kind, k.Name))])) with { Group = Today, Everyday = true };

    public static readonly Setting<int> SinceFeedAmber = EachChilds(Setting.Number("feeding.since_feed_amber", "Feeding:SinceFeedAmber", "Hours until a feed is due",
        "Then the time since the last one is marked in amber, and said to be over. It isn't advice on how often to feed.", 3, 1, 12)) with { Measure = "hours", Group = Today, Feature = Module.Switches.Feeds };

    public static readonly Setting<int> SinceFeedRed = EachChilds(Setting.Number("feeding.since_feed_red", "Feeding:SinceFeedRed", "Hours until a feed is overdue",
        "Then it's marked in red. It's more than the hours until it's due. It isn't advice on how often to feed.", 4, 2, 24)) with { Measure = "hours", Group = Today, Feature = Module.Switches.Feeds, MoreThan = "feeding.since_feed_amber" };

    public static readonly Setting<bool> SinceFeedColour = Own(Setting.Flag("feeding.since_feed_colour", "Feeding:SinceFeedColour", "Colour a long time since the baby's last feed",
        "Amber after {feeding.since_feed_amber} and red after {feeding.since_feed_red}, or a child's own hours. It's said in words whether or not it's coloured.", on: true)) with { Group = Today, Everyday = true, Feature = Module.Switches.Feeds };

    public static readonly Setting<string> CardButton = Own(Setting.Choice("feeding.card_button", "Feeding:CardButton", "Baby's button on Home", "What the button on Feeding's card logs.", "feed",
        [.. Web.Marks.ToLog.Select(k => (k.Kind, k.Name))])) with { Group = Today, Everyday = true };

    /// <summary>For how long only: when it's been long since a feed is nobody's to set.</summary>
    public static readonly Setting<int> StillFeeding = EachChilds(Setting.Number("feeding.still_feeding", "Feeding:StillFeeding", "Offer to end a breastfeed for", "While its length isn't said, Today asks if it's still going. After this it was only never timed.", 180, 30, 360))
        with { Measure = "minutes", Group = Today, Feature = Module.Switches.Feeds };

    public static readonly Setting<int> LatestShown = Homes(Setting.Number("feeding.latest_shown", "Feeding:LatestShown", "Baby's recent activity on Today", "How many rows are listed at most.", 15, 5, 40)) with { Measure = "records", Group = Today };

    public static readonly Setting<int> LatestDays = Homes(Setting.Number("feeding.latest_days", "Feeding:LatestDays", "How far back Today's recent activity goes", "For the list of what was recorded of the baby lately.", 3, 1, 7)) with { Measure = "days", Group = Today };

    public static readonly Setting<int> NewFoodsShown = Food(Setting.Number("feeding.new_foods_shown", "Feeding:NewFoodsShown", "New baby foods on Today", "How many of the latest to be tried are listed.", 3, 1, 10)) with { Measure = "foods", Group = Today };

    public static readonly Setting<int> PlannedShown = Food(Setting.Number("feeding.planned_shown", "Feeding:PlannedShown", "Planned baby meals on Today", "At least this many of the next, and always all of today's.", 3, 1, 10)) with { Measure = "meals", Group = Today };

    // Logging. The two amounts only fill a box in: they're nobody's advice, and a medicine has nothing like them.

    public static readonly Setting<int> ExpressedStarts = EachChilds(Setting.Number("feeding.expressed_starts", "Feeding:ExpressedStarts", "Expressed milk box starts at",
        "Only what a new feed's box has in it until you change it. It isn't advice on how much to give.", 60, 10, 300)) with { Measure = "mL", Group = Logging, Feature = Module.Switches.Feeds };

    public static readonly Setting<int> FormulaStarts = EachChilds(Setting.Number("feeding.formula_starts", "Feeding:FormulaStarts", "Formula box starts at",
        "Only what a new feed's box has in it until you change it. It isn't advice on how much to give.", 110, 10, 300)) with { Measure = "mL", Group = Logging, Feature = Module.Switches.Formula };

    public static readonly Setting<string> AmountStep = Homes(Setting.Choice("feeding.amount_step", "Feeding:AmountStep", "More and less milk go by", "Each press of the buttons beside an amount of milk.", "10",
        [("5", "5 mL"), ("10", "10 mL"), ("20", "20 mL"), ("30", "30 mL")])) with { Group = Logging, Feature = Module.Switches.Feeds };

    public static readonly Setting<int> TimeStep = Homes(Setting.Number("feeding.time_step", "Feeding:TimeStep", "Baby's time buttons, small step", "The buttons that move a time earlier or later.", 5, 1, 60)) with { Measure = "minutes", Group = Logging };

    public static readonly Setting<int> TimeLeap = Homes(Setting.Number("feeding.time_leap", "Feeding:TimeLeap", "Baby's time buttons, big step", "The same as the small step, and there's one button each way.", 15, 1, 60)) with { Measure = "minutes", Group = Logging };

    // Which meal it is by the time. Each ends before the next can, so they're always in order.

    public static readonly Setting<TimeOnly> BreakfastEnds = Food(Setting.TimeOfDay("feeding.breakfast_ends", "Feeding:BreakfastEnds", "Baby's food is breakfast until", "When nobody says which meal it was. Meals already logged stay as they are.", new(10, 0), new(7, 0), new(11, 30))) with { Group = Logging };

    public static readonly Setting<TimeOnly> LunchEnds = Food(Setting.TimeOfDay("feeding.lunch_ends", "Feeding:LunchEnds", "Baby's food is lunch until", "When nobody says which meal it was. Meals already logged stay as they are.", new(14, 0), new(12, 0), new(15, 30))) with { Group = Logging };

    public static readonly Setting<TimeOnly> SnackEnds = Food(Setting.TimeOfDay("feeding.snack_ends", "Feeding:SnackEnds", "Baby's food is a snack until", "And dinner after that, when nobody says which meal it was. Meals already logged stay as they are.", new(17, 0), new(16, 0), new(20, 0))) with { Group = Logging };

    // Foods

    /// <summary>Before the day only: that it's due, and that it's overdue, is said whatever this is.</summary>
    public static readonly Setting<int> DueSoon = Food(Setting.Number("feeding.due_soon", "Feeding:DueSoon", "Say a baby food is due soon", "This long before the day. Due and overdue are always said.", 2, 0, 7)) with { Measure = "days", NoneIsOff = true };

    public static readonly Setting<int> LatelyDays = Food(Setting.Number("feeding.lately_days", "Feeding:LatelyDays", "Baby foods had lately", "How far back “Lately” goes when you choose what was eaten.", 14, 3, 60)) with { Measure = "days" };

    public static readonly Setting<int> LatelyFoods = Food(Setting.Number("feeding.lately_foods", "Feeding:LatelyFoods", "Most baby foods under “Lately”", "The rest are below it, by kind.", 12, 4, 30)) with { Measure = "foods" };

    public static readonly Setting<string> PickerOpens = Own(Food(Setting.Choice("feeding.picker_opens", "Feeding:PickerOpens", "Order of baby foods to choose from", "What the list opens in. It can be changed there each time.", "suggested",
        [("suggested", "Suggested"), ("name", "A to Z"), ("last", "Recent")])));

    public static readonly Setting<string> FoodsView = Own(Food(Setting.Choice("feeding.foods_view", "Feeding:FoodsView", "Baby's foods page opens as", "It can be changed there each time.", "cards", [("cards", "Cards"), ("list", "List")])));

    public static readonly Setting<string> FoodsSort = Own(Food(Setting.Choice("feeding.foods_sort", "Feeding:FoodsSort", "Baby's foods page is in order of", "It can be changed there each time.", "name", [("name", "Name"), ("-last", "Last had, newest first")])));

    /// <summary>Only longer: a reaction can come days after, and what caused it is to be near the top.</summary>
    public static readonly Setting<int> ReactionFoods = Food(Setting.Number("feeding.reaction_foods", "Feeding:ReactionFoods", "Foods to suspect first in a reaction", "Those given this lately are put first. Every other food is below them.", 3, 3, 7)) with { Measure = "days" };

    // Sleep, and further down what looks back. The API answers for 92 days at most. The night is a window that always goes over midnight, however it's set.

    public static readonly Setting<TimeOnly> NightStarts = EachChilds(Setting.TimeOfDay("feeding.night_starts", "Feeding:NightStarts", "Baby's night starts at", "The sleep chart counts a sleep begun from then as the night's. Past days are counted that way too, and no record changes.", new(18, 0), new(16, 0), new(23, 59)))
        with { Group = Nights, Feature = Module.Switches.Sleep };

    public static readonly Setting<TimeOnly> NightEnds = EachChilds(Setting.TimeOfDay("feeding.night_ends", "Feeding:NightEnds", "Baby's night ends at", "The sleep chart counts a sleep begun from then as the day's. Past days are counted that way too, and no record changes.", new(6, 0), new(4, 0), new(10, 0)))
        with { Group = Nights, Feature = Module.Switches.Sleep };

    public static readonly Setting<int> SleepDays = Homes(Setting.Number("feeding.sleep_days", "Feeding:SleepDays", "Days on the baby's Sleep page", "How far back it lists them.", 30, 14, 90)) with { Measure = "days", Group = Nights, Feature = Module.Switches.Sleep };

    // Looking back

    public static readonly Setting<string> TimelineView = Own(Setting.Choice("feeding.timeline_view", "Feeding:TimelineView", "Baby's timeline opens as", "It can be changed there each time.", "ribbon", [("list", "List"), ("ribbon", "Ribbon"), ("lanes", "Lanes")])) with { Group = Looking, Everyday = true };

    public static readonly Setting<string> TimelineDays = Own(Setting.Choice("feeding.timeline_days", "Feeding:TimelineDays", "Days the baby's timeline opens on", "It can be changed there each time.", "7", [("7", "7 days"), ("30", "30 days"), ("90", "90 days")])) with { Group = Looking };

    public static readonly Setting<string> ChartDays = Own(Setting.Choice("feeding.chart_days", "Feeding:ChartDays", "Days the baby's charts open on", "As usual is 30 days for breastfeeding and solids, a day for the nursery, and 7 days for the rest. Growth goes by age.", "usual",
        [("usual", "As usual"), ("7", "7 days"), ("30", "30 days"), ("90", "90 days")])) with { Group = Looking, Everyday = true };

    public static readonly Setting<int> VitaminDDays = Homes(Setting.Number("feeding.vitamin_d_days", "Feeding:VitaminDDays", "Days on the vitamin D page", "How many days it shows. When it's next due doesn't go by this.", 30, 14, 90)) with { Measure = "days", Group = Looking, Feature = Module.Switches.VitaminD };

    public static readonly Setting<int> ObservationDays = Homes(Setting.Number("feeding.observation_days", "Feeding:ObservationDays", "Days on the baby's Observations page", "How far back it lists them. Never less than Medicines lists doses for.", 90, 14, 90)) with { Measure = "days", Group = Looking };

    /// <summary>A list and nothing else: whether another may be given is always worked out from every dose.</summary>
    public static readonly Setting<int> DosesListed = Homes(Setting.Number("feeding.doses_listed", "Feeding:DosesListed", "Days of past doses on Medicines", "How far back each medicine lists what was given. Whether another may be given doesn't go by this.", 14, 7, 90))
        with { Measure = "days", Needs = FeedingPolicies.Medicines, Group = Looking, Feature = Module.Switches.Medicines };

    public static readonly Setting<int> PlanDays = Food(Setting.Number("feeding.plan_days", "Feeding:PlanDays", "Days on the baby's food plan", "Today and the days after.", 14, 7, 60)) with { Measure = "days" };

    // Whoever runs Foyer's

    /// <summary>The API lets a few more be asked for (<see cref="Web.TimelineAt"/> asks for a day at each end).</summary>
    public static readonly Setting<int> TimelineLongest = Runs(Setting.Number("feeding.timeline_longest", "Feeding:TimelineLongest", "Most days on the baby's timeline at once", "More takes a phone longer to draw.", 90, 30, 180)) with { Measure = "days" };

    /// <summary>No more than it was: it comes in one request, and Foyer takes none over 30 MB.</summary>
    public static readonly Setting<int> FileSize = Runs(Setting.Size("feeding.file_size", "Feeding:FileSize", "Largest file of baby records brought in", "A bigger one is refused.", LargestFile, 1 << 20, LargestFile));
    public const int LargestFile = 25 << 20;

    public static readonly Setting<TimeSpan> FileHeld = Runs(Setting.Duration("feeding.file_held", "Feeding:FileHeld", "Keep a checked file of baby records for", "While whoever sent it decides whether to bring it in.", TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(60)));

    /// <summary>Its key is the one it had before it was a setting.</summary>
    public static readonly Setting<int> RoomEvery = Room(Setting.Number("feeding.room_every", "Ecowitt:PollMinutes", "Read the baby's room sensors every", "The nursery chart has a point for each.", 15, 1, 60)) with { Measure = "minutes", Takes = Takes.NextRound };

    /// <summary>Ask <see cref="Ways.RoomOld"/>.</summary>
    public static readonly Setting<int> RoomOld = Room(Setting.Number("feeding.room_old", "Feeding:RoomOld", "The baby's room reading is old after", "Then it's no longer shown as the room now. Never less than twice how often it's read.", 30, 5, 120)) with { Measure = "minutes" };

    public static readonly Setting<TimeSpan> RoomRefresh = Room(Setting.Duration("feeding.room_refresh", "Feeding:RoomRefresh", "Open pages ask for the baby's room every", "It's seen this long after it's read.", TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)));

    public static readonly Setting<TimeSpan> SensorWait = Room(Setting.Duration("feeding.sensor_wait", "Feeding:SensorWait", "Wait for the baby's room sensors", "Then it's tried again at the next reading.", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30)));

    public static readonly Setting<TimeSpan> PageRefresh = Runs(Setting.Duration("feeding.page_refresh", "Feeding:PageRefresh", "Open baby pages look again every", "They're told of a change at once. This is for one they missed, and for when a medicine may be given.", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2)));

    public static readonly Setting<TimeSpan> AgesRefresh = Runs(Setting.Duration("feeding.ages_refresh", "Feeding:AgesRefresh", "“2h 10m ago” is worked out again every", "On an open page of the baby's.", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)));

    /// <summary>There's no none: it's what keeps the second tap of two off Start again.</summary>
    public static readonly Setting<string> ButtonRest = Runs(PartSettings.Moments("feeding.button_rest", "Feeding:ButtonRest", "A baby's button that changes rests for", "One that now does something else, so that a second tap isn't taken for it.", 800, 500, 800, 1000, 1500, 2000));

    /// <summary>Only longer than it was, like the next: they stop one press being recorded twice, a dose among them.</summary>
    public static readonly Setting<int> SamePress = Runs(Setting.Number("feeding.same_press", "Feeding:SamePress", "“Log now” again is the same food within", "Pressed again this soon, by anyone, it's recorded once.", 1, 1, 5)) with { Measure = "minutes", Feature = Module.Switches.Solids };

    public static readonly Setting<int> SameRecord = Runs(Setting.Number("feeding.same_record", "Feeding:SameRecord", "A baby record sent twice is one for", "A phone that didn't hear back sends it again.", 5, 5, 30)) with { Measure = "minutes" };

    public static readonly Setting<TimeSpan> CameraStuck = Camera(Setting.Duration("feeding.camera_stuck", "Feeding:CameraStuck", "The baby's picture is asked for again after", "When it has stopped moving for this long.", TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(12)));

    public static readonly Setting<TimeSpan> CameraUnwatched = Camera(Setting.Duration("feeding.camera_unwatched", "Feeding:CameraUnwatched", "End the baby's picture once unwatched for", "A page behind others may say it's watching only once a minute.", TimeSpan.FromSeconds(150), TimeSpan.FromSeconds(75), TimeSpan.FromSeconds(300)));

    public static readonly Setting<int> CameraWatching = Camera(Setting.Number("feeding.camera_watching", "Feeding:CameraWatching", "Most of the baby's pictures for one person", "Taken up again after Foyer restarts. A phone and a computer are two.", 10, 5, 20)) with { Measure = "pictures" };

    public static readonly Setting<TimeSpan> CameraWait = Camera(Setting.Duration("feeding.camera_wait", "Feeding:CameraWait", "Wait for the baby's camera", "Then the page says it isn't answering, and tries again.", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30)));

    /// <summary>What Foyer's Lumen may do besides look, once it's on here (Foyer's ADR-0022).</summary>
    public static readonly Setting<bool> LumenPatterns = Lumens(Setting.Flag("feeding.lumen_patterns", "Feeding:LumenPatterns", "Lumen points out patterns in the baby's records", "Such as a long gap between feeds, said with an answer though nobody asked for it. Never as medical advice.", on: true));
    public static readonly Setting<bool> LumenFoods = Lumens(Setting.Flag("feeding.lumen_foods", "Feeding:LumenFoods", "Lumen may suggest baby foods and meals", "Never one after a reaction to it.", on: true)) with { Feature = Module.Switches.Solids };
    public static readonly Setting<bool> LumenEvents = Lumens(Setting.Flag("feeding.lumen_events", "Feeding:LumenEvents", "Lumen may draft baby events", "Nothing is logged until somebody says yes.", on: true)) with { Feature = Module.Switches.Events };
    public static readonly Setting<bool> LumenCatalog = Lumens(Setting.Flag("feeding.lumen_catalog", "Feeding:LumenCatalog", "Lumen may draft new baby foods and meals", "Nothing is added until somebody says yes.", on: true)) with { Feature = Module.Switches.Solids };
    public static readonly Setting<bool> LumenPlan = Lumens(Setting.Flag("feeding.lumen_plan", "Feeding:LumenPlan", "Lumen may draft the baby's food plan", "Nothing is planned until somebody says yes.", on: true)) with { Feature = Module.Switches.Solids };

    public static IReadOnlyList<Setting> All { get; } =
    [
        FeedsLogged, NappyLogging, ChildColour, QuickTiles, CardButton, SinceFeedAmber, SinceFeedRed, SinceFeedColour, StillFeeding, LatestShown, LatestDays, NewFoodsShown, PlannedShown,
        ExpressedStarts, FormulaStarts, AmountStep, TimeStep, TimeLeap, BreakfastEnds, LunchEnds, SnackEnds,
        DueSoon, LatelyDays, LatelyFoods, PickerOpens, FoodsView, FoodsSort, ReactionFoods, PlanDays,
        NightStarts, NightEnds, SleepDays, TimelineView, TimelineDays, ChartDays, VitaminDDays, ObservationDays, DosesListed,
        TimelineLongest, FileSize, FileHeld, RoomEvery, RoomOld, RoomRefresh, SensorWait, PageRefresh, AgesRefresh, ButtonRest, SamePress, SameRecord, CameraStuck, CameraUnwatched, CameraWatching, CameraWait,
        LumenPatterns, LumenFoods, LumenEvents, LumenCatalog, LumenPlan,
    ];

    // The home's, by whoever may change the baby's details.
    private static Setting<T> Homes<T>(Setting<T> setting) => setting with { Needs = FeedingPolicies.Baby };
    private static Setting<T> Lumens<T>(Setting<T> setting) => Homes(setting) with { Group = "Lumen" };
    // And one child's.
    private static Setting<T> EachChilds<T>(Setting<T> setting) => Homes(setting) with { Lowest = SettingLevel.Subject };
    // And a person's own.
    private static Setting<T> Own<T>(Setting<T> setting) => setting with { Needs = setting.Needs ?? FeedingPolicies.Baby, Lowest = SettingLevel.Person };
    // The home's, by whoever looks after foods.
    private static Setting<T> Food<T>(Setting<T> setting) => setting with { Needs = FeedingPolicies.Food, Group = Foods, Feature = Module.Switches.Solids };
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = Running };
    private static Setting<T> Room<T>(Setting<T> setting) => Runs(setting) with { Feature = Module.Switches.Room };
    private static Setting<T> Camera<T>(Setting<T> setting) => Runs(setting) with { Feature = Module.Switches.Camera };
}

public readonly record struct FeedHours(int Amber, int Red);

/// <summary>What's in force of <see cref="FeedingSettings"/>, for the home, for whoever is asking, or for one child.</summary>
public sealed class Ways(ISettings settings, IHttpContextAccessor http)
{
    public T Get<T>(Setting<T> setting) => settings.Get(setting);
    /// <summary>A person's own, or the home's where nobody is asking.</summary>
    public T Mine<T>(Setting<T> setting) => settings.Get(setting, http.HttpContext?.User is { } user ? Whom.Person(user) : Whom.Home);
    /// <summary>One child's, or the home's when it isn't known whose it is.</summary>
    public T Of<T>(Setting<T> setting, int? baby) => settings.Get(setting, baby is { } id ? Whom.For(Web.FeedingChildren.IdOf(id)) : Whom.Home);

    /// <summary>Whether this child has a value of their own for anything.</summary>
    public bool Differ(int baby)
    {
        return Has(FeedingSettings.FeedsLogged) || Has(FeedingSettings.SinceFeedAmber) || Has(FeedingSettings.SinceFeedRed) || Has(FeedingSettings.NappyLogging) || Has(FeedingSettings.StillFeeding) || Has(FeedingSettings.ExpressedStarts) || Has(FeedingSettings.FormulaStarts) || Has(FeedingSettings.NightStarts) || Has(FeedingSettings.NightEnds);
        bool Has<T>(Setting<T> setting) where T : notnull => !Of(setting, baby).Equals(Get(setting));
    }

    /// <summary>What <see cref="FeedingSettings.NappyLogging"/> is kept as.</summary>
    public const string Full = "full", Basic = "basic", NotLogged = "none", WithFood = "food";

    public const string NappiesNotLogged = "Nappies aren't logged any more, so this wasn't recorded. An adult can change How nappies are logged in Foyer's settings.";

    /// <summary>What <see cref="FeedingSettings.ChildColour"/> is kept as.</summary>
    public const string ColourAlways = "always", ColourSeveral = "several", ColourNever = "never";

    public bool ShowsColour(int children) => Get(FeedingSettings.ChildColour) is var chosen && chosen != ColourNever && (chosen != ColourSeveral || children > 1);

    public string Nappies(int? baby) => Of(FeedingSettings.NappyLogging, baby);

    /// <summary>The hours after which a child's feed is due and then overdue. Red is later whatever the server's files or limits make of them.</summary>
    public FeedHours Hours(int? baby) => Of(FeedingSettings.SinceFeedAmber, baby) is var amber ? new(amber, Math.Max(Of(FeedingSettings.SinceFeedRed, baby), amber + 1)) : default;

    /// <summary>With food needs Solids: without, it's as Basic.</summary>
    public string Feeds(int? baby, bool solids) => Of(FeedingSettings.FeedsLogged, baby) is var chosen && chosen == WithFood && !solids ? Basic : chosen;

    /// <summary>Whether there's a button for a new one. With food, a feed has none of its own.</summary>
    public bool Offers(string kind, int? baby, Used on) => Logs(kind, baby) && (kind != "feed" || Feeds(baby, on[Module.Switches.Solids]) != WithFood);

    /// <summary>Whether a new one of this kind is offered for this child, besides its switch.</summary>
    public bool Logs(string kind, int? baby) => kind != "nappy" || Nappies(baby) != NotLogged;

    /// <summary>What can be logged, in the order whoever is asking has it.</summary>
    public IReadOnlyList<(string Kind, string Name, string Icon)> ToLog => [.. Mine(FeedingSettings.QuickTiles).Select(k => Web.Marks.ToLog.First(t => t.Kind == k))];

    public MealHours Meals => new(Get(FeedingSettings.BreakfastEnds), Get(FeedingSettings.LunchEnds), Get(FeedingSettings.SnackEnds));
    public NightHours Night(int? baby) => new(Of(FeedingSettings.NightStarts, baby), Of(FeedingSettings.NightEnds, baby));

    /// <summary>The minutes a time's buttons move it by, "5,15": the same twice is once.</summary>
    public string Moves => string.Join(',', new[] { Get(FeedingSettings.TimeStep), Get(FeedingSettings.TimeLeap) }.Distinct().Order());

    /// <summary>Medicines sends whoever wants every dose of one there, so it's never the shorter.</summary>
    public int ObservationDays => Math.Max(Get(FeedingSettings.ObservationDays), Get(FeedingSettings.DosesListed));

    public string FileTooBig => $"That file is over {Math.Round(Get(FeedingSettings.FileSize) / (double)(1 << 20), 1).ToString(CultureInfo.InvariantCulture)} MB.";

    /// <summary>One reading missed isn't an old one.</summary>
    public TimeSpan RoomOld => PartSettings.Longer(TimeSpan.FromMinutes(Get(FeedingSettings.RoomOld)), 2 * TimeSpan.FromMinutes(Get(FeedingSettings.RoomEvery)));

    /// <summary>What the scripts wait by, in thousandths of a second, and only what isn't as usual: null when it all is (assets/children.js).</summary>
    public string? Waits
    {
        get
        {
            var changed = new (string Name, int Now, int Usual)[]
            {
                Wait("refresh", FeedingSettings.PageRefresh), Wait("ages", FeedingSettings.AgesRefresh), Wait("stuck", FeedingSettings.CameraStuck),
                ("rest", int.Parse(Get(FeedingSettings.ButtonRest), CultureInfo.InvariantCulture), int.Parse(FeedingSettings.ButtonRest.Usual, CultureInfo.InvariantCulture)),
            }.Where(w => w.Now != w.Usual).ToDictionary(w => w.Name, w => w.Now);
            return changed.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(changed);

            (string, int, int) Wait(string name, Setting<TimeSpan> setting) => (name, (int)Get(setting).TotalMilliseconds, (int)setting.Of(setting.Usual).TotalMilliseconds);
        }
    }
}

/// <summary>Which meal it is by the time, when nobody says.</summary>
public sealed record MealHours(TimeOnly BreakfastEnds, TimeOnly LunchEnds, TimeOnly SnackEnds)
{
    public MealType At(TimeOnly time) => time < BreakfastEnds ? MealType.Breakfast : time < LunchEnds ? MealType.Lunch : time < SnackEnds ? MealType.Snack : MealType.Dinner;

    /// <summary>In minutes from midnight, for the form's script.</summary>
    public string Text => string.Join(',', new[] { BreakfastEnds, LunchEnds, SnackEnds }.Select(t => (int)t.ToTimeSpan().TotalMinutes));
}

/// <summary>When a sleep is the night's, by when it began.</summary>
public sealed record NightHours(TimeOnly Starts, TimeOnly Ends)
{
    /// <summary>It always goes over midnight.</summary>
    public bool Has(TimeOnly began) => began >= Starts || began < Ends;
}
