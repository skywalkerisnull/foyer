using System.Globalization;

namespace Foyer;

/// <summary>How long parts and pages wait for each other: whoever runs Foyer's to set, and read in every container.</summary>
public static class PartSettings
{
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = "Parts" };

    /// <summary>Tried first: too short, and no part is ever heard on a slow machine.</summary>
    public static Setting<string> AnswerWait { get; } = Runs(Moments("home.part_answer", "Home:PartAnswer", "How long a page waits for a part",
        "Then it's shown without what that part has.", 1000, 300, 500, 1000, 1500, 2000, 3000, 4000, 5000)) with { Risky = true };

    /// <summary>To reach another container at all, for one of its own pages.</summary>
    public static Setting<string> ConnectWait { get; } = Runs(Moments("home.part_connect", "Home:PartConnect", "How long to try to reach a part's container",
        "For the part's own pages, where it runs apart.", 2000, 500, 1000, 2000, 3000, 5000, 10_000));

    /// <summary>A choice of times of which some are less than a second, which <see cref="Setting.Duration"/> can't say. Kept in thousandths, and read with <see cref="Moment"/>.</summary>
    public static Setting<string> Moments(string id, string key, string title, string description, int usual, params int[] choices) =>
        Setting.Choice(id, key, title, description, Text(usual), [.. choices.Select(c => (Text(c), c == 1000 ? "1 second" : (c / 1000m).ToString("0.#", CultureInfo.InvariantCulture) + " seconds"))]);

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
    public static TimeSpan Moment(this ISettings settings, Setting<string> setting) => TimeSpan.FromMilliseconds(int.Parse(settings.Get(setting), CultureInfo.InvariantCulture));

    public static Setting<TimeSpan> Beat { get; } = Runs(Setting.Duration("home.parts_beat", "Home:PartsBeat", "How often parts say they're running",
        "Each part's container says so for its parts.", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30)));

    /// <summary>Ask <see cref="SilenceOf"/>.</summary>
    public static Setting<TimeSpan> Silence { get; } = Runs(Setting.Duration("home.parts_silence", "Home:PartsSilence", "When a part is taken to have stopped",
        "Once it has said nothing for this long. Never less than twice how often it says so. One that's stopped as it should be says so at once.", TimeSpan.FromSeconds(75), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2)));

    public static IReadOnlyList<Setting> All { get; } = [AnswerWait, ConnectWait, Beat, Silence];

    public static TimeSpan AnswerWithin(this ISettings settings) => settings.Moment(AnswerWait);

    /// <summary>How long a part may say nothing: one beat missed is never enough.</summary>
    public static TimeSpan SilenceOf(ISettings settings) => Longer(settings.Get(Silence), 2 * settings.Get(Beat));

    /// <summary>For two settings of which one can't sensibly be less than the other.</summary>
    public static TimeSpan Longer(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
