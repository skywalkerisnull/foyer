using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Weather;

namespace Foyer.Host.Moving;

/// <summary>Moving home: what may be done, and what would change (ADR-0027).</summary>
internal static class MoveRules
{
    /// <summary>As far ahead as somebody means to move.</summary>
    public const int MostDaysAhead = 730;
    private static readonly CultureInfo Words = CultureInfo.InvariantCulture;

    /// <summary>Whether the clocks in both say the same, for a year from now: two with other names may, and two that say the same in winter may not in summer.</summary>
    public static bool ClocksAgree(TimeZoneInfo a, TimeZoneInfo b, DateTimeOffset now) => ApartAt(a, b, now) is null;

    /// <summary>The first moment in the coming year when they don't.</summary>
    private static DateTimeOffset? ApartAt(TimeZoneInfo a, TimeZoneInfo b, DateTimeOffset now)
    {
        for (var at = now; at <= now.AddDays(366); at = at.AddHours(6)) if (a.GetUtcOffset(at) != b.GetUtcOffset(at)) return at;
        return null;
    }

    /// <summary>"1 hour ahead of here", "1 hour ahead of here from October", or null when the clocks there are these.</summary>
    public static string? Differs(TimeZoneInfo there, TimeZoneInfo here, DateTimeOffset now) => ApartAt(there, here, now) is not { } at ? null
        : Zones.Differs(there, here, at)!.Replace(" home", " here", StringComparison.Ordinal) + (at == now ? "" : $" from {TimeZoneInfo.ConvertTime(at, here).ToString("MMMM", Words)}");

    /// <summary>Why it can't be moved to yet, or null.</summary>
    public static string? Refuses(string name, TimeZoneInfo there, TimeZoneInfo here, DateTimeOffset now) => Differs(there, here, now) is { } by
        ? $"{name} is {by}. Foyer can’t move a home to another time zone yet, so the clock here stays as it is." : null;

    /// <summary>The last day it can be taken back.</summary>
    public static DateOnly TakeBackUntil(DateTimeOffset switched, int days, TimeZoneInfo zone) => WeatherRules.DayOf(switched, zone).AddDays(days);

    /// <summary>What a place is called to begin with: "Mallee Hollow, New South Wales" is Mallee Hollow.</summary>
    public static string ShortName(string town) => town.Split(',')[0].Trim() is { Length: > 0 } name ? name : "Our home";

    public static Foyer.Climate ClimateOf(PlaceFacts place) => (Foyer.Climate)(place.Climate != 0 ? place.Climate : place.SuggestedClimate);

    public static string Date(DateOnly day) => day.ToString("yyyy-MM-dd", Words);
    private static string MonthDay(DateOnly? day) => day?.ToString("MM-dd", Words) ?? "";

    /// <summary>"7 June to 20 August".</summary>
    public static string Frost(PlaceFacts place) => place.UsualFirstFrost is { } first && place.UsualLastFrost is { } last ? $"{first.ToString("d MMMM", Words)} to {last.ToString("d MMMM", Words)}" : place.ClimateTo is null ? "Not known" : "Hardly ever";

    /// <summary>What changes of Foyer's own.</summary>
    /// <param name="now">Where they are, as it is.</param>
    public static MoveGroup Place(HomeEntity now, HomeEntity to, TimeZoneInfo zone)
    {
        var group = new MoveGroup { Title = "Where you are", Changes = { Change("Home", now.Name, to.Name), Change("Time", $"{Zones.Place(zone.Id)} time", "The same", "The clocks are the same there, so no time already written down changes.") } };
        if (!now.HasPlace)
        {
            group.Changes.Add(Change("Weather", "None", "None until you choose", "You choose where the weather comes from after the move."));
            return group;
        }

        group.Changes.Add(Change("Weather", ShortName(now.Town), ShortName(to.Town), now.Source switch
        {
            PlaceFacts.HomeAssistant => "It comes from Home Assistant, which stays quiet until you say what it has in the new home.",
            PlaceFacts.OpenMeteo => $"What was written down for {ShortName(now.Town)} is kept.",
            _ => "You choose where the weather comes from after the move.",
        }));
        var later = to.LookAt is not null || to.ClimateTo is null;
        var (was, will) = (ClimateOf(now), ClimateOf(to));
        group.Changes.Add(Change("Climate", Said(was), later && will == Foyer.Climate.Unknown ? "Not known yet" : Said(will), later ? $"Foyer works it out from ten years of weather there." : ""));
        group.Changes.Add(Change("Frost", Frost(now), later && to.UsualFirstFrost is null ? "Not known yet" : Frost(to), now.OwnFirstFrost is not null ? "The days you typed yourself stay with the old home." : ""));
        return group;

        static string Said(Foyer.Climate climate) => climate == Foyer.Climate.Unknown ? "Not known" : ClimateRules.Name(climate);
    }

    public static MoveChange Change(string what, string now, string after, string note = "") => new() { What = what, Now = now, After = after, Note = note };

    public static LivedIn ToContract(HomeEntity home) => new()
    {
        Id = home.Id.ToString(), Name = home.Name, Town = home.Town, TimeZone = home.Zone, Climate = (Contracts.Home.V1.Climate)ClimateOf(home), FirstFrost = MonthDay(home.UsualFirstFrost), LastFrost = MonthDay(home.UsualLastFrost),
        From = Day(home.FromAt, home), Until = Day(home.UntilAt, home),
    };

    private static string Day(DateTimeOffset? at, HomeEntity home) => at is { } moment ? Date(WeatherRules.DayOf(moment, Zones.Find(home.Zone) ?? TimeZoneInfo.Utc)) : "";

    /// <summary>The things to say of, room by room, whichever app they're from. A room is what somebody typed, so "kitchen" is the Kitchen. Those in none come after the rooms, then what isn't a thing.</summary>
    public static IReadOnlyList<MovingRoom> Rooms(IEnumerable<Contracts.Home.V1.MovingThing> things) =>
    [
        .. things.GroupBy(t => (t.Kept, Key: Tidy(t.Room).ToUpperInvariant())).OrderBy(g => g.Key.Kept).ThenBy(g => g.Key.Key.Length == 0).ThenBy(g => g.Key.Key, StringComparer.Ordinal)
            .Select(g => new MovingRoom(g.Key.Key.Length == 0 ? "Not in a room" : Tidy(g.First().Room), g.Key.Kept, [.. g.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)])),
    ];

    /// <summary>"Mise, Potager and Tablinum".</summary>
    public static string List(IReadOnlyList<string> names) => names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    private static string Tidy(string room) => string.Join(' ', room.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <param name="Kept">People and places they go on using or don't, rather than things.</param>
internal sealed record MovingRoom(string Name, bool Kept, IReadOnlyList<Contracts.Home.V1.MovingThing> Things)
{
    public int Left => Things.Count(t => t.Said == Contracts.Home.V1.MovingWay.Unspecified);
}
