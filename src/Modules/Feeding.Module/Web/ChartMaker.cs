using System.Globalization;
using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>Turns the API's figures into charts. A day with nothing recorded is a gap, and today isn't in an average, as it isn't over.</summary>
public sealed class ChartMaker(FeedingClient api, Household home)
{
    public Task<Chart> MakeAsync(ChartAt at, CancellationToken ct) => at.Name switch
    {
        "intake" => IntakeAsync(at, ct), "feeds" => FeedsAsync(at, ct), "breastfeeding" => BreastAsync(at, ct), "sleep" => SleepAsync(at, ct), "nappies" => NappiesAsync(at, ct),
        "medicines" => MedicinesAsync(at, ct), "temperature" => TemperatureAsync(at, ct), "growth" => GrowthAsync(at, ct), "solids" => SolidsAsync(at, ct), _ => NurseryAsync(at, ct),
    };

    private async Task<Chart> IntakeAsync(ChartAt at, CancellationToken ct)
    {
        var days = await DaysAsync(at, d => d.Feeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No feeds recorded in this time.");
        var (unmeasured, unreadable) = (days.Values.Sum(d => d.UnmeasuredFeeds), days.Values.Sum(d => d.UnreadableFeeds));
        return new($"{Mean(days, d => d.EbmMl + d.FormulaMl):0} mL a day",
            Average + (unmeasured > 0 ? $" {Words.Count(unmeasured, "feed has", "feeds have")} no amount, and {(unmeasured == 1 ? "isn't" : "aren't")} counted." : "")
            + (unreadable > 0 ? $" {Words.Count(unreadable, "feed has", "feeds have")} an amount that can't be read as a number, and {(unreadable == 1 ? "isn't" : "aren't")} counted." : ""),
            [new Plot("Milk by bottle", "mL", ["Expressed", "Formula"]) { Slots = Slots(at, days, [d => d.EbmMl, d => d.FormulaMl], v => $"{v.Sum():0} mL: {v[0]:0} expressed, {v[1]:0} formula"), Bottom = Dates(at) }.Scaled(least: 100)],
            ["Day", "Expressed, mL", "Formula, mL", "Total, mL"], Rows(days, d => [$"{d.EbmMl}", $"{d.FormulaMl}", $"{d.EbmMl + d.FormulaMl}"]));
    }

    private async Task<Chart> FeedsAsync(ChartAt at, CancellationToken ct)
    {
        var days = await DaysAsync(at, d => d.Feeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No feeds recorded in this time.");
        IReadOnlyList<string> columns = ["Day", "Feeds", "Breast", "Expressed", "Formula", "Usually apart"];
        var rows = Rows(days, d => [$"{d.Feeds}", $"{d.BreastFeeds}", $"{d.EbmFeeds}", $"{d.FormulaFeeds}", d.HasUsualGapMinutes ? Household.Span(d.UsualGapMinutes) : "–"]);
        if (at.View == "count")
            return new($"{Mean(days, d => d.Feeds):0.#} feeds a day", Average, [new Plot("Feeds", "feeds", ["Feeds"]) { Slots = Slots(at, days, [d => d.Feeds], v => $"{v[0]:0.#} feeds"), Bottom = Dates(at), Whole = true }.Scaled()], columns, rows);

        var apart = days.Where(d => d.Value.HasUsualGapMinutes).ToDictionary();
        if (apart.Count == 0) return Chart.Nothing("Two feeds are needed to say how far apart they are.");
        return new($"{Span(Mean(apart, d => d.UsualGapMinutes))} apart", "The middle one of each day's gaps, from the start of one feed to the start of the next. " + Average,
            [new Plot("Usual time between feeds", "hours", ["Hours apart"]) { Slots = Slots(at, apart, [d => d.UsualGapMinutes / 60d], v => $"{Span(v[0] * 60)} apart"), Bottom = Dates(at) }.Scaled()], columns, rows);
    }

    private async Task<Chart> BreastAsync(ChartAt at, CancellationToken ct)
    {
        var days = await DaysAsync(at, d => d.TimedBreastFeeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No breastfeeds with their minutes recorded in this time.");
        IReadOnlyList<string> columns = ["Day", "Minutes", "Feeds timed", "Minutes a feed"];
        var rows = Rows(days, d => [$"{d.BreastMinutes}", $"{d.TimedBreastFeeds}", $"{Each(d):0}"]);
        static double Each(ChartDay d) => (double)d.BreastMinutes / d.TimedBreastFeeds;
        return at.View == "total"
            ? new($"{Span(Mean(days, d => d.BreastMinutes))} a day", "Of the feeds that were timed. " + Average,
                [new Plot("At the breast", "minutes", ["Minutes"]) { Slots = Slots(at, days, [d => d.BreastMinutes], v => $"{v[0]:0} minutes"), Bottom = Dates(at) }.Scaled()], columns, rows)
            : new($"{Whole(days).Sum(d => d.BreastMinutes) / (double)Whole(days).Sum(d => d.TimedBreastFeeds):0} minutes a feed", "Of the feeds that were timed.",
                [new Plot("Minutes a feed", "minutes", ["Minutes a feed"]) { Slots = Slots(at, days, [Each], v => $"{v[0]:0} minutes a feed"), Bottom = Dates(at) }.Scaled()], columns, rows);
    }

    private async Task<Chart> SleepAsync(ChartAt at, CancellationToken ct)
    {
        var answer = await api.ChartDaysAsync(at.First, at.Last, home.Zone.Id, ct);
        var days = ByDate(answer.Days.Where(d => d.Sleeps > 0));
        var overlong = answer.Days.Sum(d => d.OverlongSleeps);
        var wrong = overlong > 0 ? $" {Words.Count(overlong, "sleep is", "sleeps are")} down as longer than a day, so {(overlong == 1 ? "isn't" : "aren't")} counted: one of the times must be wrong." : "";
        if (days.Count == 0) return Chart.Nothing((overlong > 0 ? "No other sleep recorded in this time." : "No sleep recorded in this time.") + wrong);
        IReadOnlyList<string> columns = ["Day", "Night", "Day", "Total", "Longest"];
        var rows = Rows(days, d => [Household.Span(d.NightMinutes), Household.Span(d.DayMinutes), Household.Span(d.NightMinutes + d.DayMinutes), Household.Span(d.LongestSleepMinutes)]);
        const string Belongs = "A sleep belongs to the day it ended. ";
        if (at.View == "hours")
        {
            return new(MostlyAsleep(answer.AsleepByHour), "How much of each hour was slept, on a usual day in this time. Today isn't in it until it's over." + wrong,
                [new Plot("Asleep, by hour", "%", ["Asleep"]) { Slots = [.. answer.AsleepByHour.Select((share, hour) => new PlotSlot($"{hour:00}:00 to {(hour + 1) % 24:00}:00: asleep {share * 100:0}%", [share * 100]))], Bottom = [.. Enumerable.Range(0, 5).Select(n => (n / 4d, $"{n * 6 % 24:00}:00"))], To = 100, Step = 25 }],
                ["Hour", "Asleep"], [.. answer.AsleepByHour.Select((share, hour) => (IReadOnlyList<string>)[$"{hour:00}:00", $"{share * 100:0}%"])]);
        }

        return at.View == "longest"
            ? new($"{Span(Mean(days, d => d.LongestSleepMinutes))} at the longest", Belongs + Average + wrong,
                [new Plot("Longest sleep", "hours", ["Longest sleep"]) { Slots = Slots(at, days, [d => d.LongestSleepMinutes / 60d], v => $"longest {Span(v[0] * 60)}"), Bottom = Dates(at) }.Scaled()], columns, rows)
            : new($"{Span(Mean(days, d => d.NightMinutes + d.DayMinutes))} a day", $"Night is a sleep begun from 18:00 to before 06:00. {Belongs}{Average}{wrong}",
                [new Plot("Sleep", "hours", ["Night", "Day"]) { Slots = Slots(at, days, [d => d.NightMinutes / 60d, d => d.DayMinutes / 60d], v => $"{Span(v.Sum() * 60)}: night {Span(v[0] * 60)}, day {Span(v[1] * 60)}"), Bottom = Dates(at) }.Scaled()], columns, rows);
    }

    /// <summary>The longest stretch of the hours most slept, or near enough to it. It can go past midnight.</summary>
    public static string MostlyAsleep(IReadOnlyList<double> byHour)
    {
        var most = byHour.Count == 24 ? byHour.Max() : 0;
        if (most <= 0) return "No hour stands out";
        bool Near(int hour) => byHour[hour % 24] >= most - 0.05;
        if (Enumerable.Range(0, 24).All(Near)) return "No hour stands out";
        var (start, length) = Enumerable.Range(0, 24).Where(h => Near(h) && !Near(h + 23)).Select(h => (h, Enumerable.Range(0, 24).TakeWhile(n => Near(h + n)).Count())).MaxBy(run => run.Item2);
        return $"Most often asleep from {start:00}:00 to {(start + length) % 24:00}:00";
    }

    private async Task<Chart> NappiesAsync(ChartAt at, CancellationToken ct)
    {
        var days = await DaysAsync(at, d => d.Wet + d.Dirty > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No nappies recorded in this time.");
        return new($"{Mean(days, d => d.Wet):0.#} wet and {Mean(days, d => d.Dirty):0.#} dirty a day",
            Average + " The bars count every wet nappy, small ones too. From the fifth day, at least 5 heavy disposables or 6 very wet cloth nappies in 24 hours is usual for a baby fed only on breast milk. Ask a nurse or doctor about fewer.",
            [
                new Plot("Wet", "nappies", ["Wet"]) { Slots = Slots(at, days, [d => d.Wet], v => $"{v[0]:0.#} wet"), Bottom = Dates(at), Limit = (5, "5 wet"), Whole = true }.Scaled(),
                new Plot("Dirty", "nappies", ["Dirty"]) { Slots = Slots(at, days, [d => d.Dirty], v => $"{v[0]:0.#} dirty"), Bottom = Dates(at), Colour = 2, Whole = true }.Scaled(),
            ], ["Day", "Wet", "Dirty"], Rows(days, d => [$"{d.Wet}", $"{d.Dirty}"]));
    }

    private async Task<Chart> MedicinesAsync(ChartAt at, CancellationToken ct)
    {
        var medicines = (await api.ChartDosesAsync(at.First, at.Last, home.Zone.Id, ct)).Medicines;
        if (medicines.Count == 0) return Chart.Nothing("No medicines given in this time.");
        var over = medicines.Where(m => m.HasMaxDoses).SelectMany(m => m.Days.Where(d => d.MostInPeriod > m.MaxDoses)).Count();
        return new(over > 0 ? $"More than allowed on {Words.Count(over, "day", "days")}" : Words.Count(medicines.Sum(m => m.Days.Sum(d => d.Doses)), "dose", "doses"),
            "Each bar is the most given in any one period of the medicine's own rule, which can take in the day before. The rules are as they're set now." + (at.Range == "year" ? " A bar is the most in its week." : ""),
            [
                .. medicines.Select(m =>
                {
                    var days = m.Days.ToDictionary(d => Day(d.Date));
                    return new Plot(m.Name, $"doses in {m.PeriodHours}h", ["Doses"])
                    {
                        Slots = [.. Buckets(at).Select(b => days.Where(d => d.Key >= b.First && d.Key <= b.Last).Select(d => d.Value).ToList() is { Count: > 0 } given
                            ? new PlotSlot($"{b.Name}: at most {given.Max(d => d.MostInPeriod)} in {m.PeriodHours}h{(m.HasMaxDoses ? $", {m.MaxDoses} allowed" : "")}", [given.Max(d => d.MostInPeriod)]) : new PlotSlot($"{b.Name}: none given", null))],
                        Bottom = Dates(at), Limit = m.HasMaxDoses ? (m.MaxDoses, $"{m.MaxDoses} allowed") : null, Whole = true,
                    }.Scaled();
                }),
            ], ["Day", "Medicine", "Doses that day", "Most in one period"],
            [.. medicines.SelectMany(m => m.Days.Select(d => (d, m))).OrderByDescending(r => r.d.Date, StringComparer.Ordinal).Select(r => (IReadOnlyList<string>)[Date(Day(r.d.Date)), r.m.Name, $"{r.d.Doses}", $"{r.d.MostInPeriod} in {r.m.PeriodHours}h{(r.m.HasMaxDoses ? $" of {r.m.MaxDoses}" : "")}"])]);
    }

    private async Task<Chart> TemperatureAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        var taken = new List<Measurement>();
        // The list gives 92 days at a time.
        for (var start = from; start < to; start = start.AddDays(90)) taken.AddRange((await api.BetweenAsync<ListMeasurementsResponse>("measurements", start, start.AddDays(90) < to ? start.AddDays(90) : to, ct)).Measurements);
        taken = [.. taken.Where(m => m.HasTemperatureC).DistinctBy(m => m.Id).OrderBy(m => m.Time.ToDateTime())];
        if (taken.Count == 0) return Chart.Nothing("No temperatures recorded in this time.");
        var points = taken.Select(m => new PlotPoint((m.Time.ToDateTime() - from) / (to - from), m.TemperatureC, $"{Moment(m.Time)}: {m.TemperatureC:0.0} °C")).ToList();
        var highest = taken.MaxBy(m => m.TemperatureC)!;
        return new($"{highest.TemperatureC:0.0} °C at the highest", $"On {Moment(highest.Time)}. A fever is 38 °C or more. A baby under 3 months with one needs a doctor straight away.",
            [new Plot("Temperature", "°C", ["Temperature"]) { Dots = points, Bottom = Dates(at, points: true), Limit = (38, "38 °C") }.Scaled(fromNought: false, least: 38.5)],
            ["When", "°C"], [.. Enumerable.Reverse(taken).Select(m => (IReadOnlyList<string>)[Moment(m.Time), $"{m.TemperatureC:0.0}"])]);
    }

    private async Task<Chart> GrowthAsync(ChartAt at, CancellationToken ct)
    {
        var growth = await api.GrowthAsync(home.Zone.Id, ct);
        if (growth.Points.Count == 0) return Chart.Nothing("No weight, length or head measured yet.");
        var about = growth.State switch
        {
            GrowthState.NoBirthDate => "Put the date of birth on the baby's Profile to see these by age, beside the WHO's standards.",
            GrowthState.NoSex => "Boys and girls have different standards. Say which on the baby's Profile to see them.",
            _ => "The lines are the WHO's 3rd, 15th, 50th, 85th and 97th percentiles: of 100 healthy babies, how many are smaller. How a baby follows a line over time says more than which one it is. For one born early, ask a nurse about a corrected age.",
        };
        var aged = growth.State != GrowthState.NoBirthDate;
        // Unless one was chosen, the shortest that has the latest in it.
        var range = at.Range.Length > 0 ? at.Range : !aged ? "12" : growth.Points.Max(p => p.AgeMonths) switch { <= 6 => "6", <= 12 => "12", _ => "24" };
        var months = int.Parse(range, CultureInfo.InvariantCulture);
        var plots = new List<Plot>();
        foreach (var (measure, name, unit) in Sizes)
        {
            var points = growth.Points.Where(p => p.Measure == measure && (!aged || p.AgeMonths >= 0 && p.AgeMonths <= months)).ToList();
            if (points.Count == 0) continue;
            var (from, to) = (points[0].Time.ToDateTime(), points[^1].Time.ToDateTime());
            // One alone goes in the middle.
            double Across(GrowthPoint p) => aged ? p.AgeMonths / months : to > from ? (p.Time.ToDateTime() - from) / (to - from) : 0.5;
            var dots = points.Select(p => new PlotPoint(Across(p), p.Figure, $"{Moment(p.Time)}: {Size(p)}")).ToList();
            plots.Add(new Plot(name, unit, [name])
            {
                Lines = [.. growth.Curves.Where(c => c.Measure == measure).Select(c => new PlotLine([.. c.AgesMonths.Zip(c.Figures).Where(p => p.First <= months).Select(p => new PlotPoint(p.First / months, p.Second))], Ordinal(c.Percentile), c.Percentile == 50))],
                Measured = [new(dots)], Dots = dots,
                Bottom = aged ? [.. Enumerable.Range(0, months / (months / 6) + 1).Select(n => (n / 6d, n == 6 ? $"{months} mo" : $"{n * months / 6}"))]
                    : to > from ? [(0, Short(home.Local(points[0].Time))), (1, Short(home.Local(points[^1].Time)))] : [(0.5, Short(home.Local(points[0].Time)))],
            }.Scaled(fromNought: false));
        }

        var later = aged ? growth.Points.Count(p => p.AgeMonths > months) : 0;
        var left = later > 0 ? months == 24 ? $" The standards here stop at 2 years, so {later} later {(later == 1 ? "is" : "are")} only in the figures below." : $" {later} later {(later == 1 ? "is" : "are")} in a longer range."
            : plots.Count == 0 ? " Nothing was measured in this time." : "";
        var latest = growth.Points.GroupBy(p => p.Measure).Select(g => g.Last()).OrderBy(p => p.Measure).ToList();
        return new(Size(latest[0]), about + left, plots, ["When", "What", "Figure", "Percentile"],
            [.. growth.Points.Reverse().Select(p => (IReadOnlyList<string>)[Moment(p.Time), Sizes.First(s => s.Item1 == p.Measure).Item2, Figure(p), p.HasPercentile ? Percentile(p) : "–"])]) { Range = range };

        static string Figure(GrowthPoint p) => $"{Words.Figure(Math.Round(p.Figure, 2))} {Sizes.First(s => s.Item1 == p.Measure).Item3}";
        static string Percentile(GrowthPoint p) => p.Percentile < 1 ? "below the 1st" : p.Percentile > 99 ? "above the 99th" : Ordinal((int)Math.Round(p.Percentile));
        static string Size(GrowthPoint p) => Figure(p) + (p.HasPercentile ? $", {Percentile(p)} percentile" : "");
    }

    private static readonly IReadOnlyList<(GrowthMeasure, string, string)> Sizes = [(GrowthMeasure.Weight, "Weight", "kg"), (GrowthMeasure.Length, "Length", "cm"), (GrowthMeasure.Head, "Round the head", "cm")];

    private async Task<Chart> SolidsAsync(ChartAt at, CancellationToken ct)
    {
        var weeks = (await api.ChartSolidsAsync(at.First, at.Last, ct)).Weeks.ToDictionary(w => Day(w.Date));
        if (weeks.Count == 0) return Chart.Nothing("No solid food recorded in this time.");
        var first = at.First.AddDays(-(((int)at.First.DayOfWeek + 6) % 7));
        var all = Enumerable.Range(0, (at.Last.DayNumber - first.DayNumber) / 7 + 1).Select(n => first.AddDays(7 * n)).ToList();
        IReadOnlyList<(double, string)> bottom = [.. new[] { 0, all.Count / 2, all.Count - 1 }.Distinct().Select(n => ((n + 0.5) / all.Count, Short(all[n])))];
        return new($"{Words.Count(weeks.Values.Max(w => w.Foods), "food", "foods")} in the fullest week", "Different foods in each week, from Monday. Allergens are egg, nuts, milk and the other common ones.",
            [
                new Plot("Different foods", "foods", ["Allergens", "Other foods"]) { Slots = [.. all.Select(w => weeks.TryGetValue(w, out var had) && had.Foods > 0 ? new PlotSlot($"Week of {Short(w)}: {Words.Count(had.Foods, "food", "foods")}, {Words.Count(had.Allergens, "allergen", "allergens")}", [had.Allergens, had.Foods - had.Allergens]) : new PlotSlot($"Week of {Short(w)}: nothing recorded", null))], Bottom = bottom, Whole = true }.Scaled(),
                new Plot("Reactions", "reactions", ["Reactions"]) { Slots = [.. all.Select(w => weeks.TryGetValue(w, out var had) && had.Reactions > 0 ? new PlotSlot($"Week of {Short(w)}: {Words.Count(had.Reactions, "reaction", "reactions")}", [had.Reactions]) : new PlotSlot($"Week of {Short(w)}: no reactions", null))], Bottom = bottom, Colour = 3, Whole = true }.Scaled(least: 2),
            ], ["Week from", "Foods", "Allergens", "Reactions"], [.. weeks.OrderByDescending(w => w.Key).Select(w => (IReadOnlyList<string>)[Date(w.Key), $"{w.Value.Foods}", $"{w.Value.Allergens}", $"{w.Value.Reactions}"])]);
    }

    private async Task<Chart> NurseryAsync(ChartAt at, CancellationToken ct)
    {
        var room = await api.ChartRoomAsync(at.First, at.Last, home.Zone.Id, ct);
        if (room.Sensor.Length == 0) return Chart.Nothing("No sensor is chosen for the nursery.");
        if (room.Temperatures.Count == 0) return Chart.Nothing("Nothing from the nursery's sensor in this time.");
        var (from, to) = Instants(at);
        // Where the sensor was silent the line breaks.
        var lines = new List<List<PlotPoint>>();
        RoomTemperature? last = null;
        foreach (var t in room.Temperatures)
        {
            if (last is null || (t.Time.ToDateTime() - last.Time.ToDateTime()).TotalMinutes > 3 * room.MinutesEach) lines.Add([]);
            lines[^1].Add(new((t.Time.ToDateTime() - from) / (to - from), t.TemperatureC, $"{Moment(t.Time)}: {t.TemperatureC:0.0} °C"));
            last = t;
        }

        return new($"{last!.TemperatureC:0.0} °C", $"{room.Sensor}, {Moment(last.Time)}. From {room.Temperatures.Min(t => t.TemperatureC):0.0} to {room.Temperatures.Max(t => t.TemperatureC):0.0} °C, each point the average of {(room.MinutesEach < 60 ? $"{room.MinutesEach} minutes" : Words.Count(room.MinutesEach / 60, "hour", "hours"))}.",
            [new Plot("Nursery", "°C", ["Nursery"]) { Measured = [.. lines.Select(l => new PlotLine(l))], Bottom = Dates(at, points: true) }.Scaled(fromNought: false)],
            ["When", "°C"], [.. room.Temperatures.Reverse().Select(t => (IReadOnlyList<string>)[Moment(t.Time), $"{t.TemperatureC:0.0}"])]);
    }

    // What several share.

    private const string Average = "An average of the full days with any recorded.";

    private async Task<Dictionary<DateOnly, ChartDay>> DaysAsync(ChartAt at, Func<ChartDay, bool> counts, CancellationToken ct) => ByDate((await api.ChartDaysAsync(at.First, at.Last, home.Zone.Id, ct)).Days.Where(counts));
    private static Dictionary<DateOnly, ChartDay> ByDate(IEnumerable<ChartDay> days) => days.ToDictionary(d => Day(d.Date));

    /// <summary>The days that are over, or today when it's all there is.</summary>
    private List<ChartDay> Whole(Dictionary<DateOnly, ChartDay> days) => days.Where(d => d.Key < home.Today).Select(d => d.Value).ToList() is { Count: > 0 } over ? over : [.. days.Values];
    private double Mean(Dictionary<DateOnly, ChartDay> days, Func<ChartDay, double> figure) => Whole(days).Average(figure);

    /// <summary>A day each, or in a year a week each, which is then the average of its days.</summary>
    private List<(DateOnly First, DateOnly Last, string Name)> Buckets(ChartAt at) => at.Range == "year"
        ? [.. Enumerable.Range(0, 52).Select(n => at.First.AddDays(7 * n)).Select(d => (d, d.AddDays(6), $"Week of {Short(d)}"))]
        : [.. Enumerable.Range(0, at.Days).Select(n => at.First.AddDays(n)).Select(d => (d, d, d == home.Today ? "Today so far" : d.ToString("ddd d MMM", CultureInfo.InvariantCulture)))];

    private List<PlotSlot> Slots(ChartAt at, Dictionary<DateOnly, ChartDay> days, IReadOnlyList<Func<ChartDay, double>> figures, Func<IReadOnlyList<double>, string> say) =>
    [
        .. Buckets(at).Select(b =>
        {
            var its = days.Where(d => d.Key >= b.First && d.Key <= b.Last && (b.First == b.Last || d.Key < home.Today)).Select(d => d.Value).ToList();
            if (its.Count == 0) return new PlotSlot($"{b.Name}: nothing recorded", null);
            var values = figures.Select(f => its.Average(f)).ToList();
            return new PlotSlot($"{b.Name}: {say(values)}{(b.First == b.Last ? "" : " a day")}", values);
        }),
    ];

    /// <summary>A few dates along the bottom. Bars are named at their middle, and points at the start of the day.</summary>
    private static List<(double, string)> Dates(ChartAt at, bool points = false)
    {
        var (count, each) = at.Range switch { "7" => (7, 1), "30" => (30, 7), "90" => (90, 21), _ => (52, 13) };
        var days = at.Range == "year" ? 7 : 1;
        return [.. Enumerable.Range(0, count).Where(n => n % each == 0).Select(n => ((n + (points ? 0 : 0.5)) / count, at.First.AddDays(n * days).ToString(at.Range == "7" ? "ddd" : "d MMM", CultureInfo.InvariantCulture)))];
    }

    private static List<IReadOnlyList<string>> Rows(Dictionary<DateOnly, ChartDay> days, Func<ChartDay, string[]> cells) => [.. days.OrderByDescending(d => d.Key).Select(d => (IReadOnlyList<string>)[Date(d.Key), .. cells(d.Value)])];

    private (DateTime From, DateTime To) Instants(ChartAt at) => (LocalTimes.StartOf(at.First, home.Zone), LocalTimes.StartOf(at.Last.AddDays(1), home.Zone));
    private static DateOnly Day(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Date(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string Short(DateOnly day) => day.ToString("d MMM", CultureInfo.InvariantCulture);
    private static string Short(DateTime at) => Short(DateOnly.FromDateTime(at));
    private string Moment(Google.Protobuf.WellKnownTypes.Timestamp at) => home.Local(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    private static string Span(double minutes) => Household.Span((int)Math.Round(minutes));
    private static string Ordinal(int n) => n + (n % 100 is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
}
