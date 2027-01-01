using Tablinum.Bins;
using Tablinum.Infrastructure;

namespace Tablinum;

/// <summary>
/// What a home, a person or whoever runs Foyer may set of Tablinum (ADR-0019). Read them each time, never into a constant. Not here, as they're
/// protections: one paper at a time from each person, how slowly one may arrive, and what kinds of file are kept.
/// </summary>
public static class TablinumSettings
{
    private const string Jobs = "Jobs", Shown = "What's shown", Running = "Limits";

    // Jobs

    public static readonly Setting<int> EarlyCounts = Homes(Setting.Number("tablinum.early_counts", "Tablinum:EarlyCounts", "Done early still counts as this year's", "For a job on the same day each year: done this close before its day, or so late that the next is this close, it's done for that one too. Dates already set stay.", 60, 0, 120)) with { Measure = "days early", Group = Jobs };

    public static readonly Setting<int> NewJobEvery = Homes(Setting.Number("tablinum.new_job_every", "Tablinum:NewJobEvery", "A new job starts as every", "Each job says its own.", 3, 1, 120)) with { Measure = "months", Group = Jobs };

    public static readonly Setting<int> WarrantyNotice = Homes(Setting.Number("tablinum.warranty_notice", "Tablinum:WarrantyNotice", "Say a warranty is ending", "How long before, in Needs a look.", 30, 7, 120)) with { Measure = "days before", Group = Jobs, Everyday = true };

    public static readonly Setting<int> BuyNotice = Homes(Setting.Number("tablinum.buy_notice", "Tablinum:BuyNotice", "Say what to buy for a job", "How long before it's needed, in Needs a look.", 14, 1, 60)) with { Measure = "days before", Group = Jobs, Everyday = true };

    /// <summary>With the next, the hours somebody is told of something to buy that ran short after its own moment. That moment is theirs to choose, with their notifications.</summary>
    public static readonly Setting<TimeOnly> LateFrom = Own(Setting.TimeOfDay("tablinum.late_from", "Tablinum:LateFrom", "Late news of what to buy, from", "When something runs short after you'd have been told, you hear only between these times.", new TimeOnly(8, 0))) with { Group = Jobs, Takes = Takes.NextRound };

    public static readonly Setting<TimeOnly> LateUntil = Own(Setting.TimeOfDay("tablinum.late_until", "Tablinum:LateUntil", "Late news of what to buy, until", "The same time as it starts is any time of day.", new TimeOnly(20, 0))) with { Group = Jobs, Takes = Takes.NextRound };

    /// <summary>With the next, when people are told of a booked visit. The home's, and not each person's: everybody has to have cleared the benches by then.</summary>
    public static readonly Setting<int> VisitNotice = Homes(Setting.Number("tablinum.visit_notice", "Tablinum:VisitNotice", "Say that a booked visit is coming", "To whoever's job it is, or to everyone when it's anyone's. With 0 it's on the day.", 1, 0, 7)) with { Measure = "days before", Group = Jobs, Takes = Takes.NextRound, Everyday = true };

    public static readonly Setting<TimeOnly> VisitNoticeAt = Homes(Setting.TimeOfDay("tablinum.visit_notice_at", "Tablinum:VisitNoticeAt", "Say that a booked visit is coming, at", "The time of day.", new TimeOnly(17, 0))) with { Group = Jobs, Takes = Takes.NextRound };

    public static readonly Setting<bool> SpareBattery = Homes(Setting.Flag("tablinum.spare_battery", "Tablinum:SpareBattery", "Keep a spare battery in the house", "Batteries of rooms that run low without warning, such as a sensor's, are on the list to buy when there aren't enough for one more change.", on: true)) with { Group = Jobs };

    // What's shown

    public static readonly Setting<int> SearchShows = Homes(Setting.Number("tablinum.search_shows", "Tablinum:SearchShows", "House results shown in a search", "The most from the house in Foyer's search.", 12, 1, 30)) with { Group = Shown };

    public static readonly Setting<int> CardShows = Homes(Setting.Number("tablinum.card_shows", "Tablinum:CardShows", "House jobs shown on Home", "The most that are named. The rest are counted.", 3, 1, 30)) with { Measure = "jobs", Group = Shown };

    public static readonly Setting<int> DoneShows = Homes(Setting.Number("tablinum.done_shows", "Tablinum:DoneShows", "House work shown under Done", "The latest, on the Upkeep page. All of it is a page further.", 5, 1, 30)) with { Measure = "records", Group = Shown };

    // For whoever runs Foyer

    /// <summary>No more than 20 MB: sent as JSON it's a third bigger, and no request over 30 MB is let in.</summary>
    public static readonly Setting<int> PaperSize = Runs(Setting.Size("tablinum.paper_size", "Tablinum:PaperSize", "Largest paper", "Those already kept stay, whatever their size.", 10 << 20, 1 << 20, 20 << 20));

    public static readonly Setting<int> PapersEach = Runs(Setting.Number("tablinum.papers_each", "Tablinum:PapersEach", "Papers for each thing", "One that has more keeps them, and takes no others.", 50, 10, 200)) with { Measure = "papers" };

    /// <summary>No more than 4: of the largest a paper may be, 8 could take 1 GB of the 1.5 GB every part shares.</summary>
    public static readonly Setting<int> UploadsAtOnce = Runs(Setting.Number("tablinum.uploads_at_once", "Tablinum:UploadsAtOnce", "Papers let in at once", "The rest wait their turn. Each is held in memory while it's saved, at a few times its size.", 2, 1, 4)) with { Measure = "papers" };

    /// <summary>There's none for the most: it would only hide some from whoever asks for them.</summary>
    public static readonly Setting<int> WorkPage = Runs(Setting.Number("tablinum.work_page", "Tablinum:WorkPage", "Records of work in one answer", "When whatever asks doesn't say how many.", 50, 10, 200)) with { Measure = "records" };

    public static readonly Setting<TimeSpan> StillWorth = Runs(Setting.Duration("tablinum.still_worth", "Tablinum:StillWorth", "A house reminder is still worth sending for", "After its moment, when Foyer was restarting.", TimeSpan.FromHours(12), TimeSpan.FromHours(1), TimeSpan.FromHours(48))) with { Takes = Takes.NextRound };

    public static readonly Setting<TimeSpan> RemindersLook = Runs(Setting.Duration("tablinum.reminders_look", "Tablinum:RemindersLook", "Look for house reminders to send every", "One can be this late.", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10))) with { Takes = Takes.NextRound };

    public static IReadOnlyList<Setting> All { get; } =
    [
        BinSettings.Day, BinSettings.Holidays, BinSettings.Never, BinSettings.Remind, BinSettings.RemindAt, BinSettings.BringIn, BinSettings.BringInAt, BinSettings.Calendar, BinSettings.OnCalendar,
        WarrantyNotice, BuyNotice, EarlyCounts, NewJobEvery, LateFrom, LateUntil, VisitNotice, VisitNoticeAt, SpareBattery, SearchShows, CardShows, DoneShows, PaperSize, PapersEach, UploadsAtOnce, WorkPage, StillWorth, RemindersLook,
    ];

    /// <summary>What it is until somebody says otherwise.</summary>
    public static T Usually<T>(this Setting<T> setting) => setting.Of(setting.Usual);

    // The home's, by whoever sets up the upkeep.
    internal static Setting<T> Homes<T>(Setting<T> setting) => setting with { Needs = TablinumPermissions.Upkeep };
    // And an adult's own.
    private static Setting<T> Own<T>(Setting<T> setting) => setting with { Needs = TablinumPermissions.Upkeep, Lowest = SettingLevel.Person };
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = Running };
}
