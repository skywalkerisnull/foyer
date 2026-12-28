namespace Foyer;

/// <summary>How long parts and pages wait for each other: whoever runs Foyer's to set, and read in every container.</summary>
public static class PartSettings
{
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = "Parts" };

    /// <summary>In thousandths of a second. Tried first: too short, and no part is ever heard on a slow machine.</summary>
    public static Setting<int> AnswerWait { get; } = Runs(Setting.Number("home.part_answer", "Home:PartAnswer", "How long a page waits for a part",
        "Then it's shown without what that part has. In thousandths of a second.", 1000, 300, 5000)) with { Measure = "milliseconds", Risky = true };

    /// <summary>To reach another container at all, for one of its own pages.</summary>
    public static Setting<int> ConnectWait { get; } = Runs(Setting.Number("home.part_connect", "Home:PartConnect", "How long to try to reach a part's container",
        "For the part's own pages, where it runs apart. In thousandths of a second.", 2000, 500, 10_000)) with { Measure = "milliseconds" };

    public static Setting<TimeSpan> Beat { get; } = Runs(Setting.Duration("home.parts_beat", "Home:PartsBeat", "How often parts say they're running",
        "Each part's container says so for its parts.", TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30))) with { Takes = Takes.NextRound };

    /// <summary>Ask <see cref="SilenceOf"/>.</summary>
    public static Setting<TimeSpan> Silence { get; } = Runs(Setting.Duration("home.parts_silence", "Home:PartsSilence", "When a part is taken to have stopped",
        "Once it has said nothing for this long. Never less than twice how often it says so.", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2)));

    public static IReadOnlyList<Setting> All { get; } = [AnswerWait, ConnectWait, Beat, Silence];

    public static TimeSpan AnswerWithin(this ISettings settings) => TimeSpan.FromMilliseconds(settings.Get(AnswerWait));

    /// <summary>How long a part may say nothing: one beat missed is never enough.</summary>
    public static TimeSpan SilenceOf(ISettings settings) => Longer(settings.Get(Silence), 2 * settings.Get(Beat));

    /// <summary>For two settings of which one can't sensibly be less than the other.</summary>
    public static TimeSpan Longer(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
