using System.Globalization;
using Feeding.Contracts.V1;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

namespace Feeding.Module.Web;

/// <summary>The charts with a mark for every feed, or for every hour of every day.</summary>
public sealed partial class ChartMaker
{
    private static readonly IReadOnlyList<ChartPart> Milks = [new("breast", "Breast", "dot1", "breast"), new("ebm", "Expressed", "dot2", "ebm"), new("formula", "Formula", "dot3", "formula")];
    private static readonly ChartPart OtherPart = new("other", "Other milk", "dot4", "other");
    private static readonly IReadOnlyList<string> MilkColours = ["breast", "ebm", "formula"];
    private static readonly IReadOnlyList<(double, string)> Hours = [.. Enumerable.Range(0, 5).Select(n => (n / 4d, $"{n * 6 % 24:00}:00"))];

    /// <summary>A list gives 92 days at a time, newest first. This is oldest first.</summary>
    private async Task<List<T>> AllAsync<TList, T>(string list, DateTime from, DateTime to, Func<TList, IEnumerable<T>> its, CancellationToken ct) where TList : IMessage, new()
    {
        var all = new List<T>();
        for (var start = from; start < to; start = start.AddDays(90)) all.AddRange(its(await api.BetweenAsync<TList>(list, start, start.AddDays(90) < to ? start.AddDays(90) : to, ct)).Reverse());
        return all;
    }

    private Task<List<Feed>> FeedsAsync(DateTime from, DateTime to, CancellationToken ct) => AllAsync<ListFeedsResponse, Feed>("feeds", from, to, l => l.Feeds, ct);

    private async Task<Chart> EachBottleAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        var feeds = (await FeedsAsync(from, to, ct)).Where(f => f.Ebm || f.Formula || f.HasOtherMilkFoodId).ToList();
        // One of both kinds is two amounts at the same time.
        var given = feeds.SelectMany(f => new[] { (f, Kind: 2, Has: f.HasEbmMl, Ml: f.EbmMl), (f, Kind: 3, Has: f.HasFormulaMl, Ml: f.FormulaMl), (f, Kind: 4, Has: f.HasOtherMilkMl, Ml: f.OtherMilkMl) }).Where(g => g.Has).ToList();
        var other = feeds.Any(f => f.HasOtherMilkFoodId);
        if (given.Count == 0) return Chart.Nothing("No bottles with an amount recorded in this time.");
        var without = feeds.Count(f => f.Ebm && !f.HasEbmMl || f.Formula && !f.HasFormulaMl || f.HasOtherMilkFoodId && !f.HasOtherMilkMl);
        var bottles = given.GroupBy(g => g.f.Id).Select(g => g.Sum(b => b.Ml)).ToList();
        string Name(int kind) => kind == 4 ? OtherPart.Name : Milks[kind - 1].Name;
        return new($"{bottles.Average():0} mL a feed", "A mark for each bottle, by when it was given." + (without > 0 ? $" {Words.Count(without, "feed has", "feeds have")} no amount that can be read, and {(without == 1 ? "isn't" : "aren't")} here." : ""),
            [
                new Plot("Each bottle", "mL", other ? ["Breast", "Expressed", "Formula", "Other milk"] : ["Breast", "Expressed", "Formula"])
                {
                    Colours = other ? [.. MilkColours, "other"] : MilkColours, Bottom = Along(at, from, to),
                    Dots = [.. given.Where(g => at.Shows(g.Kind == 4 ? OtherPart.Id : Milks[g.Kind - 1].Id)).Select(g => new PlotPoint((g.f.Time.ToDateTime() - from) / (to - from), g.Ml, $"{Moment(g.f.Time)}: {g.Ml} mL {Name(g.Kind).ToLowerInvariant()}") { Kind = g.Kind })],
                }.Scaled(least: 100),
            ], ["When", "Kind", "mL"], [.. Enumerable.Reverse(given).Select(g => (IReadOnlyList<string>)[Moment(g.f.Time), Name(g.Kind), $"{g.Ml}"])])
        {
            Parts = [.. Milks.Skip(1), .. other ? [OtherPart] : (ChartPart[])[]], Sums = [("Feeds", $"{bottles.Count}"), ("Smallest", $"{bottles.Min()} mL"), ("Largest", $"{bottles.Max()} mL")],
        };
    }

    private async Task<Chart> EachBreastfeedAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        var feeds = (await FeedsAsync(from, to, ct)).Where(f => f.Breast && f.BreastMinutes > 0).ToList();
        if (feeds.Count == 0) return Chart.Nothing("No breastfeeds with their minutes recorded in this time.");
        return new($"{feeds.Average(f => f.BreastMinutes):0} minutes a feed", "A mark for each feed that was timed, by when it began.",
            [
                new Plot("Each feed", "minutes", ["Minutes"])
                {
                    Colours = ["breast"], Bottom = Along(at, from, to),
                    Dots = [.. feeds.Select(f => new PlotPoint((f.Time.ToDateTime() - from) / (to - from), f.BreastMinutes, $"{Moment(f.Time)}: {f.BreastMinutes} minutes"))],
                }.Scaled(),
            ], ["When", "Minutes"], [.. Enumerable.Reverse(feeds).Select(f => (IReadOnlyList<string>)[Moment(f.Time), $"{f.BreastMinutes}"])])
        {
            Sums = Timed(feeds.Count, feeds.Sum(f => f.BreastMinutes), feeds.Min(f => f.BreastMinutes), feeds.Max(f => f.BreastMinutes)),
        };
    }

    private static IReadOnlyList<(string, string)> Timed(int feeds, int minutes, int shortest, int longest) =>
        [("Feeds timed", $"{feeds}"), ("Average", $"{(double)minutes / feeds:0} min"), ("Shortest", $"{shortest} min"), ("Longest", $"{longest} min"), ("Altogether", Household.Span(minutes))];

    private async Task<Chart> EachGapAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        // The first feed's gap is from one the day before.
        var feeds = await FeedsAsync(from.AddDays(-1), to, ct);
        var gaps = feeds.Zip(feeds.Skip(1), (before, f) => (f.Time, Minutes: (f.Time.ToDateTime() - before.Time.ToDateTime()).TotalMinutes)).Where(g => g.Time.ToDateTime() >= from).ToList();
        var left = LeftOut(gaps.RemoveAll(g => g.Minutes > 24 * 60));
        if (gaps.Count == 0) return Chart.Nothing("Two feeds are needed to say how far apart they are." + left);
        return new($"{Span(gaps.Average(g => g.Minutes))} apart on average", "A mark for each feed: how long it began after the one before." + left,
            [
                new Plot("Since the feed before", "hours", ["Hours apart"])
                {
                    Bottom = Along(at, from, to), Dots = [.. gaps.Select(g => new PlotPoint((g.Time.ToDateTime() - from) / (to - from), g.Minutes / 60, $"{Moment(g.Time)}: {Span(g.Minutes)} after the one before"))],
                }.Scaled(),
            ], ["When", "Since the one before"], [.. Enumerable.Reverse(gaps).Select(g => (IReadOnlyList<string>)[Moment(g.Time), Span(g.Minutes)])])
        {
            Sums = [("Shortest", Span(gaps.Min(g => g.Minutes))), ("Longest", Span(gaps.Max(g => g.Minutes)))],
        };
    }

    private async Task<Chart> FeedClockAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        var feeds = await FeedsAsync(from, to, ct);
        if (feeds.Count == 0) return Chart.Nothing("No feeds recorded in this time.");
        var dots = new List<PlotPoint>();
        foreach (var f in feeds)
        {
            var (local, say, beside) = (home.Local(f.Time), $"{Moment(f.Time)}: {Words.Of(f)}", 0);
            foreach (var (kind, given) in new[] { (1, f.Breast), (2, f.Ebm), (3, f.Formula) })
                if (given && at.Shows(Milks[kind - 1].Id)) dots.Add(new(local.TimeOfDay.TotalHours / 24, Row(at, DateOnly.FromDateTime(local)) + 0.5, say) { Kind = kind, Beside = beside++ });
        }

        var most = feeds.CountBy(f => home.Local(f.Time).Hour / 6).MaxBy(p => p.Value);
        return new($"Mostly from {most.Key * 6:00}:00 to {(most.Key + 1) * 6 % 24:00}:00", $"{Words.Count(most.Value, "feed", "feeds")} of {feeds.Count} then. A row for each day, midnight to midnight, the newest at the top.",
            [ByDay(at, "When each feed was", "time of day", ["Breast", "Expressed", "Formula"]) with { Colours = MilkColours, Dots = dots }],
            ["When", "Feed"], [.. Enumerable.Reverse(feeds).Select(f => (IReadOnlyList<string>)[Moment(f.Time), Words.Of(f)])])
        { Parts = Milks };
    }

    private async Task<Chart> SleepGridAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        // One that began the day before can be most of the first night. The rest of those days are for finding any that's too long.
        var sleeps = await AllAsync<ListSleepsResponse, Sleep>("sleeps", from.AddDays(-7), to, l => l.Sleeps, ct);
        var (minutes, overlong) = (new double[at.Days, 24], 0);
        foreach (var s in sleeps)
        {
            var (start, length) = (s.StartTime.ToDateTime(), s.EndTime is null ? home.MinutesSince(s.StartTime) : (s.EndTime.ToDateTime() - s.StartTime.ToDateTime()).TotalMinutes);
            // Longer than a day, one of its times is wrong, or nobody said it ended.
            var end = start.AddMinutes(length);
            if (length > 24 * 60)
            {
                if (s.EndTime is not null && end >= from && end < to) overlong++;
                continue;
            }

            for (var when = start; when < end;)
            {
                var local = LocalTimes.ToLocal(when, home.Zone);
                var next = when + (TimeSpan.FromHours(1) - TimeSpan.FromTicks(local.TimeOfDay.Ticks % TimeSpan.TicksPerHour));
                var row = Row(at, DateOnly.FromDateTime(local));
                if (row >= 0 && row < at.Days) minutes[row, local.Hour] += ((next < end ? next : end) - when).TotalMinutes;
                when = next;
            }
        }

        // An hour that came twice is still one square.
        double Of(int row, int hour) => Math.Min(60, minutes[row, hour]);
        var slept = Enumerable.Range(0, at.Days).Where(row => Enumerable.Range(0, 24).Any(hour => Of(row, hour) > 0)).ToList();
        if (slept.Count == 0) return Chart.Nothing((overlong > 0 ? "No other sleep recorded in this time." : "No sleep recorded in this time.") + Overlong(overlong));
        var over = slept.Where(row => at.First.AddDays(row) < home.Today).ToList() is { Count: > 0 } whole ? whole : slept;
        return new(MostlyAsleep([.. Enumerable.Range(0, 24).Select(hour => over.Average(row => Of(row, hour)) / 60)]), "A row for each day, midnight to midnight, the newest at the top. The stronger the colour, the more of that hour was slept." + Overlong(overlong),
            [
                ByDay(at, "Asleep, each day", "time of day", ["Asleep"]) with
                {
                    Colours = ["sleep"],
                    Cells = [.. from row in slept from hour in Enumerable.Range(0, 24) where Of(row, hour) >= 0.5 select new PlotCell(hour, row, Of(row, hour) / 60, $"{at.First.AddDays(row).ToString("ddd d MMM", CultureInfo.InvariantCulture)}, {hour:00}:00 to {(hour + 1) % 24:00}:00: asleep {Of(row, hour):0}m")],
                },
            ], ["Day", "Asleep", .. Enumerable.Range(0, 24).Select(hour => $"{hour:00}:00")],
            [.. Enumerable.Reverse(slept).Select(row => (IReadOnlyList<string>)[Dated(at.First.AddDays(row)), Span(Enumerable.Range(0, 24).Sum(hour => minutes[row, hour])), .. Enumerable.Range(0, 24).Select(hour => $"{Of(row, hour):0}")])]);
    }

    private static int Row(ChartAt at, DateOnly day) => day.DayNumber - at.First.DayNumber;

    /// <summary>A row for each day and the hours across it.</summary>
    private static Plot ByDay(ChartAt at, string name, string unit, IReadOnlyList<string> key)
    {
        var each = (at.Days + 7) / 8;
        return new(name, unit, key)
        {
            Rows = at.Days, To = at.Days, Bottom = Hours,
            Beside = [.. Enumerable.Range(0, at.Days).Where(row => (at.Days - 1 - row) % each == 0).Select(row => (row + 0.5, at.First.AddDays(row).ToString(at.Days <= 7 ? "ddd" : "d MMM", CultureInfo.InvariantCulture)))],
        };
    }
}
