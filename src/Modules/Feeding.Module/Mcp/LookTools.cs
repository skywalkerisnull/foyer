using System.ComponentModel;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

/// <summary>What has happened, and the figures on the pages.</summary>
[McpServerToolType]
internal sealed class LookTools(FeedingClient api, Telling tell)
{
    private const string First = "The first day, YYYY-MM-DD.";
    private const string Last = "The last day, YYYY-MM-DD.";

    [NoFeature("Says what's on, and what isn't.")]
    [Rpc("GetToday", "ListBabies")]
    [McpServerTool(Name = "get_today", Title = "Today", ReadOnly = true, OpenWorld = false)]
    [Description("What the time is there, the last feed, nappy and sleep, today's totals, with each sleep counted on the day it ended, and each medicine with when it may next be given.")]
    public async Task<string> Today([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Day(await api.TodayAsync(tell.Zone, ct));
    }

    [NoFeature("Says what's on, and what isn't.")]
    [Rpc("ListTimeline", "ListBabies")]
    [McpServerTool(Name = "get_timeline", Title = "The timeline", ReadOnly = true, OpenWorld = false)]
    [Description("Everything that happened on some days, of every kind, in a line each. At most 93 days.")]
    public async Task<string> Timeline([Description(First)] string from, [Description(Last)] string to, [Description("With what's been deleted.")] bool deleted = false, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var found = await api.TimelineAnswerAsync(Telling.Date(from), Telling.Date(to), tell.Zone, deleted, ct);
        return tell.List("entries", found.Entries, found.TurnedOff);
    }

    [ByKind]
    [Rpc("ListFeeds", "ListNappies", "ListSleeps", "ListDoses", "ListMeasurements", "ListEvents", "ListServings", "ListReactions", "ListBabies")]
    [McpServerTool(Name = "list_entries", Title = "What was logged", ReadOnly = true, OpenWorld = false)]
    [Description("Everything recorded about one kind of thing on some days. At most 92 days. A sleep belongs to the day it ended. Solids and Meal both give all solid food.")]
    public async Task<string> Entries(Entry kind, [Description(First)] string from, [Description(Last)] string to, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var (start, end) = tell.Span(from, to);
        var (first, last) = (Telling.Date(from), Telling.Date(to));
        return kind switch
        {
            Entry.Feed => tell.List("entries", (await api.BetweenAsync<ListFeedsResponse>("feeds", start, end, ct)).Feeds),
            Entry.Nappy => tell.List("entries", (await api.BetweenAsync<ListNappiesResponse>("nappies", start, end, ct)).Nappies),
            Entry.Sleep => tell.List("entries", await tell.SleepsAsync(start, end, ct)),
            Entry.Dose => tell.List("entries", (await api.BetweenAsync<ListDosesResponse>("doses", start, end, ct)).Doses),
            Entry.Measurement => tell.List("entries", (await api.BetweenAsync<ListMeasurementsResponse>("measurements", start, end, ct)).Measurements),
            Entry.Event => tell.List("entries", (await api.BetweenAsync<ListEventsResponse>("events", start, end, ct)).Events),
            Entry.Reaction => tell.List("entries", (await api.ReactionsAsync(ct)).Where(r => Telling.Date(r.Date) >= first && Telling.Date(r.Date) <= last)),
            _ => tell.List("entries", await api.ServingsAsync(first, last, ct)),
        };
    }

    [ByKind]
    [Rpc("GetFeed", "GetNappy", "GetSleep", "GetDose", "GetMeasurement", "GetEvent", "GetServing", "GetReaction", "ListBabies")]
    [McpServerTool(Name = "get_entry", Title = "One thing that was logged", ReadOnly = true, OpenWorld = false)]
    [Description("Everything recorded about one thing.")]
    public async Task<string> One(Entry kind, [Description("From get_timeline, with its kind.")] int id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(kind switch
    {
        Entry.Feed => await api.GetAsync<Feed>("feed", id, ct),
        Entry.Nappy => await api.GetAsync<Nappy>("nappy", id, ct),
        Entry.Sleep => await api.GetAsync<Sleep>("sleep", id, ct),
        Entry.Dose => await api.GetAsync<Dose>("dose", id, ct),
        Entry.Measurement => await api.GetAsync<Measurement>("measurement", id, ct),
        Entry.Event => await api.GetAsync<Event>("event", id, ct),
        Entry.Reaction => await api.GetAsync<Reaction>("reaction", id, ct),
        Entry.Solids => await api.GetAsync<Serving>("solids", id, ct),
        Entry.Meal => (Google.Protobuf.IMessage)await api.GetAsync<Serving>("meal", id, ct),
        _ => throw new McpException("Check kind."),
    });
    }

    [NeedsFeature(Switches.Events)]
    [Rpc("ListEvents", "ListBabies")]
    [McpServerTool(Name = "find_events", Title = "Find an event", ReadOnly = true, OpenWorld = false)]
    [Description("Milestones, health notes and other events with these words in them, whenever they were. The 50 newest.")]
    public async Task<string> Events(string words, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return string.IsNullOrWhiteSpace(words) ? throw new McpException("Say what to look for.") : tell.List("events", await api.EventsAsync(words.Trim(), ct));
    }

    [NeedsFeature(Switches.Feeds)]
    [Rpc("ListMilks", "ListBabies")]
    [McpServerTool(Name = "list_milks", Title = "Other milks", ReadOnly = true, OpenWorld = false)]
    [Description("The foods that are milks, such as cow's or soy, for a feed's otherMilkFoodId, the one this child is usually given, and what's been reacted to about any of them.")]
    public async Task<string> Milks([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.MilksAsync(ct));
    }

    [NeedsFeature(Switches.Room)]
    [Rpc("GetRoom")]
    [McpServerTool(Name = "get_room", Title = "The baby's room now", ReadOnly = true, OpenWorld = false)]
    [Description("The temperature in °C and humidity of the baby's room, as its sensor last read them. ROOM_STATE_OLD means the reading says nothing about now.")]
    public async Task<string> RoomNow(CancellationToken ct) => tell.Of(await api.RoomAsync(ct));

    [NeedsFeature(Switches.VitaminD)]
    [Rpc("GetVitaminD", "ListBabies")]
    [McpServerTool(Name = "get_vitamin_d", Title = "Vitamin D", ReadOnly = true, OpenWorld = false)]
    [Description("Which of the last days (30, unless the home has changed that) vitamin D was given, and how many in a row.")]
    public async Task<string> VitaminD([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.VitaminD));
        return tell.Of(await api.VitaminDAsync(tell.Zone, ct));
    }

    [NeedsFeature(Switches.Formula)]
    [Rpc("GetFormulaGuide", "ListBabies")]
    [McpServerTool(Name = "get_formula_guide", Title = "The formula guide", ReadOnly = true, OpenWorld = false)]
    [Description("About how much formula in a day and in a feed, from published amounts by weight and age. A guide only: a baby may want more or less. The state says when it can't tell.")]
    public async Task<string> Formula([Description("Leave out for the latest weight.")] double? weightKg = null, [Description("Leave out to work it out.")] int? ageMonths = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.FormulaAsync(weightKg, ageMonths, tell.Zone, ct));
    }

    [AnyFeature(Switches.Feeds, Switches.Sleep, Switches.Nappies)]
    [Rpc("ListDays", "ListBabies")]
    [McpServerTool(Name = "get_daily_totals", Title = "Day by day", ReadOnly = true, OpenWorld = false)]
    [Description("Feeds, sleep and nappies added up for each day. A sleep belongs to the day it ended.")]
    public async Task<string> Days([Description(First)] string from, [Description(Last)] string to, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.ChartDaysAsync(Telling.Date(from), Telling.Date(to), tell.Zone, ct));
    }

    [NeedsFeature(Switches.Medicines)]
    [Rpc("ListDoseDays", "ListBabies")]
    [McpServerTool(Name = "get_dose_totals", Title = "Doses by day", ReadOnly = true, OpenWorld = false)]
    [Description("How many doses of each medicine were given each day, and the most in any one of its periods.")]
    public async Task<string> Doses([Description(First)] string from, [Description(Last)] string to, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.ChartDosesAsync(Telling.Date(from), Telling.Date(to), tell.Zone, ct));
    }

    [AnyFeature(Switches.Feeds, Switches.Sleep)]
    [Rpc("GetForecast", "ListBabies")]
    [McpServerTool(Name = "get_likely_next", Title = "What's likely next", ReadOnly = true, OpenWorld = false)]
    [Description("When the next feed, sleep, waking and bedtime are likely, worked out from this baby's own last days. Give the range and how many it goes by. Where there isn't enough, say so and never make up a time. A pattern, not advice.")]
    public async Task<string> Next([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.ForecastAsync(tell.Zone, ct));
    }

    [NeedsFeature(Switches.Measurements)]
    [Rpc("GetGrowth", "ListBabies")]
    [McpServerTool(Name = "get_growth", Title = "Growth", ReadOnly = true, OpenWorld = false)]
    [Description("Every weight, length and head measurement, with its percentile by the World Health Organization's standards. The state says when there can be none.")]
    public async Task<string> Growth([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var growth = await api.GrowthAsync(tell.Zone, ct);
        growth.Curves.Clear(); // for drawing
        return tell.Of(growth);
    }

    [NeedsFeature(Switches.Solids)]
    [Rpc("ListSolidsWeeks", "ListBabies")]
    [McpServerTool(Name = "get_solids_weeks", Title = "Solids by week", ReadOnly = true, OpenWorld = false)]
    [Description("How many different foods and allergens were eaten each week, from the day the home's weeks start on, and reactions.")]
    public async Task<string> Solids([Description(First)] string from, [Description(Last)] string to, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.ChartSolidsAsync(Telling.Date(from), Telling.Date(to), ct));
    }

    [NeedsFeature(Switches.Room)]
    [Rpc("ListRoomTemperatures")]
    [McpServerTool(Name = "get_room_temperatures", Title = "The nursery's temperature", ReadOnly = true, OpenWorld = false)]
    [Description("The nursery's temperature in °C, averaged over parts of each day, with the lowest and highest read in each: a figure for each 5 minutes when at most 2 days are asked for, 15 minutes for 7, an hour for 30, and 3 hours for more. minutesEach says which. Ask for few days: a night is one or two.")]
    public async Task<string> Room([Description(First)] string from, [Description(Last)] string to, CancellationToken ct) => tell.Of(await api.ChartRoomAsync(Telling.Date(from), Telling.Date(to), tell.Zone, ct));

    [NoFeature("Counts what's kept, off or not.")]
    [Rpc("GetExportCounts", "ListBabies")]
    [McpServerTool(Name = "count_records", Title = "How many records", ReadOnly = true, OpenWorld = false)]
    [Description("How much was recorded on some days, and how many foods and medicines there are.")]
    public async Task<string> Counts([Description(First + " Leave out for from the beginning.")] string from = "", [Description(Last + " Leave out for until now.")] string to = "", [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Figures(await api.ExportCountsAsync(from, to, tell.Zone, ct));
    }

    [NoFeature("Counts what's kept, off or not.")]
    [Rpc("GetRecordsKept")]
    [McpServerTool(Name = "get_records_kept", Title = "What's kept", ReadOnly = true, OpenWorld = false)]
    [Description("How many of each kind of record are kept and how many were deleted, how much room Feeding takes up, and when a record last changed.")]
    public async Task<string> Kept(CancellationToken ct) => tell.Figures(await api.RecordsKeptAsync(ct));

    [ByKind]
    [Rpc("GetExport", "ListBabies")]
    [McpServerTool(Name = "export_records", Title = "Records as a table", ReadOnly = true, OpenWorld = false)]
    [Description("One kind of record on some days as CSV, a line each, in the household's own time. At most 92 days. list_entries has the ids; this is for a table.")]
    public async Task<string> Export(Entry kind, [Description(First)] string from, [Description(Last)] string to, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.OfKind(kind.ToString().ToLowerInvariant())));
        if (Telling.Date(to).DayNumber - Telling.Date(from).DayNumber >= 92) throw new McpException("Ask for 92 days or fewer.");
        var file = kind switch { Entry.Feed => FileKind.Feeds, Entry.Nappy => FileKind.Nappies, Entry.Sleep => FileKind.Sleeps, Entry.Dose => FileKind.Doses, Entry.Measurement => FileKind.Measurements, Entry.Reaction => FileKind.Reactions, Entry.Event => FileKind.Events, _ => FileKind.Solids };
        return System.Text.Encoding.UTF8.GetString((await api.ExportAsync(file, from, to, tell.Zone, ct)).Data).TrimStart('\uFEFF');
    }
}
