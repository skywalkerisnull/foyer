using System.Globalization;
using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>Turns the API's figures into charts. A day with nothing recorded is a gap, and today isn't in an average, as it isn't over.</summary>
public sealed partial class ChartMaker(FeedingClient api, Household home)
{
    public Task<Chart> MakeAsync(ChartAt at, CancellationToken ct) => at.Name switch
    {
        "intake" => IntakeAsync(at, ct), "feeds" => FeedsAsync(at, ct), "breastfeeding" => BreastAsync(at, ct), "sleep" => SleepAsync(at, ct), "nappies" => NappiesAsync(at, ct),
        "medicines" => MedicinesAsync(at, ct), "temperature" => TemperatureAsync(at, ct), "growth" => GrowthAsync(at, ct), "solids" => SolidsAsync(at, ct), _ => NurseryAsync(at, ct),
    };

    private async Task<Chart> IntakeAsync(ChartAt at, CancellationToken ct)
    {
        if (at.View == "each") return await EachBottleAsync(at, ct);
        var (days, wide) = await DaysAsync(at, d => d.Feeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No feeds recorded in this time.");
        var (unmeasured, unreadable) = (days.Values.Sum(d => d.UnmeasuredFeeds), days.Values.Sum(d => d.UnreadableFeeds));
        return new($"{Mean(days, d => d.EbmMl + d.FormulaMl):0} mL a day",
            Average + (unmeasured > 0 ? $" {Words.Count(unmeasured, "feed has", "feeds have")} no amount, and {(unmeasured == 1 ? "isn't" : "aren't")} counted." : "")
            + (unreadable > 0 ? $" {Words.Count(unreadable, "feed has", "feeds have")} an amount that can't be read as a number, and {(unreadable == 1 ? "isn't" : "aren't")} counted." : ""),
            [
                new Plot("Milk by bottle", "mL", ["Expressed", "Formula"])
                {
                    Colours = ["ebm", "formula"], Side = at.View == "side", Bottom = Dates(at),
                    Slots = Slots(at, days, [("ebm", d => d.EbmMl), ("formula", d => d.FormulaMl)], v => $"{v.Sum():0} mL: {v[0]:0} expressed, {v[1]:0} formula"),
                    Lines = Running(at, wide, d => (at.Shows("ebm") ? d.EbmMl : 0) + (at.Shows("formula") ? d.FormulaMl : 0)),
                }.Scaled(least: 100),
            ],
            ["Day", "Expressed, mL", "Formula, mL", "Total, mL", .. RunningColumn(at)], Rows(days, (day, d) => [$"{d.EbmMl}", $"{d.FormulaMl}", $"{d.EbmMl + d.FormulaMl}", .. RunningCell(at, wide, day, d => d.EbmMl + d.FormulaMl, n => $"{n:0}")]))
        { Parts = [Bar("ebm", "Expressed"), Bar("formula", "Formula"), .. RunningPart(at)] };
    }

    private async Task<Chart> FeedsAsync(ChartAt at, CancellationToken ct)
    {
        if (at.View == "gaps") return await EachGapAsync(at, ct);
        if (at.View == "clock") return await FeedClockAsync(at, ct);
        var (days, wide) = await DaysAsync(at, d => d.Feeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No feeds recorded in this time.");
        if (at.View == "count")
        {
            var both = days.Values.Any(d => d.BreastFeeds + d.EbmFeeds + d.FormulaFeeds > d.Feeds) ? " A feed of more than one kind is in the bar once for each." : "";
            return new($"{Mean(days, d => d.Feeds):0.#} feeds a day", Average + both,
                [
                    new Plot("Feeds", "feeds", ["Breast", "Expressed", "Formula"])
                    {
                        Colours = MilkColours, Bottom = Dates(at), Whole = true,
                        Slots = Slots(at, days, [("breast", d => d.BreastFeeds), ("ebm", d => d.EbmFeeds), ("formula", d => d.FormulaFeeds), (null, d => d.Feeds)], v => $"{v[3]:0.#} feeds: {v[0]:0.#} breast, {v[1]:0.#} expressed, {v[2]:0.#} formula"),
                        Lines = Running(at, wide, d => (at.Shows("breast") ? d.BreastFeeds : 0) + (at.Shows("ebm") ? d.EbmFeeds : 0) + (at.Shows("formula") ? d.FormulaFeeds : 0)),
                    }.Scaled(),
                ], ["Day", "Feeds", "Breast", "Expressed", "Formula", "Usually apart", .. RunningColumn(at)],
                Rows(days, (day, d) => [$"{d.Feeds}", $"{d.BreastFeeds}", $"{d.EbmFeeds}", $"{d.FormulaFeeds}", Apart(d), .. RunningCell(at, wide, day, d => d.Feeds, n => $"{n:0.#}")]))
            { Parts = [Bar("breast", "Breast"), Bar("ebm", "Expressed"), Bar("formula", "Formula"), .. RunningPart(at)] };
        }

        var apart = days.Where(d => d.Value.HasUsualGapMinutes).ToDictionary();
        var left = LeftOut(days.Values.Sum(d => d.LongGaps));
        if (apart.Count == 0) return Chart.Nothing("Two feeds are needed to say how far apart they are." + left);
        return new($"{Span(Mean(apart, d => d.UsualGapMinutes))} apart", "The middle one of each day's gaps, from the start of one feed to the start of the next. " + Average + left,
            [new Plot("Usual time between feeds", "hours", ["Hours apart"]) { Slots = Slots(at, apart, [("", d => d.UsualGapMinutes / 60d)], v => $"{Span(v[0] * 60)} apart"), Bottom = Dates(at) }.Scaled()],
            ["Day", "Usually apart", "Feeds"], Rows(days, (_, d) => [Apart(d), $"{d.Feeds}"]));

        static string Apart(ChartDay d) => d.HasUsualGapMinutes ? Household.Span(d.UsualGapMinutes) : "–";
    }

    private async Task<Chart> BreastAsync(ChartAt at, CancellationToken ct)
    {
        if (at.View == "each") return await EachBreastfeedAsync(at, ct);
        var (days, wide) = await DaysAsync(at, d => d.TimedBreastFeeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No breastfeeds with their minutes recorded in this time.");
        Func<ChartDay, double> figure = at.View == "count" ? d => d.TimedBreastFeeds : d => d.BreastMinutes;
        var plot = at.View == "count"
            ? new Plot("Feeds timed", "feeds", ["Feeds timed"]) { Slots = Slots(at, days, [("", figure)], v => $"{v[0]:0.#} feeds"), Whole = true }
            : new Plot("At the breast", "minutes", ["Minutes"]) { Slots = Slots(at, days, [("", figure)], v => $"{v[0]:0} minutes") };
        return new(at.View == "count" ? $"{Mean(days, figure):0.#} feeds a day" : $"{Span(Mean(days, figure))} a day", "Of the feeds that were timed. " + Average,
            [(plot with { Colours = ["breast"], Bottom = Dates(at), Lines = Running(at, wide, figure) }).Scaled()],
            ["Day", "Minutes", "Feeds timed", "Minutes a feed", "Shortest", "Longest", .. RunningColumn(at)],
            Rows(days, (day, d) => [$"{d.BreastMinutes}", $"{d.TimedBreastFeeds}", $"{(double)d.BreastMinutes / d.TimedBreastFeeds:0}", $"{d.ShortestBreastMinutes}", $"{d.LongestBreastMinutes}", .. RunningCell(at, wide, day, figure, n => $"{n:0.#}")]))
        {
            Parts = RunningPart(at),
            Sums = Timed(days.Values.Sum(d => d.TimedBreastFeeds), days.Values.Sum(d => d.BreastMinutes), days.Values.Min(d => d.ShortestBreastMinutes), days.Values.Max(d => d.LongestBreastMinutes)),
        };
    }

    private async Task<Chart> SleepAsync(ChartAt at, CancellationToken ct)
    {
        if (at.View == "grid") return await SleepGridAsync(at, ct);
        // The hours are of the days asked for, so the days before for the average are only asked for when there's one.
        var answer = await api.ChartDaysAsync(at.View == "total" ? Wide(at) : at.First, at.Last, home.Zone.Id, ct);
        var wide = ByDate(answer.Days.Where(d => d.Sleeps > 0));
        var days = Within(at, wide);
        var overlong = answer.Days.Where(d => Day(d.Date) >= at.First).Sum(d => d.OverlongSleeps);
        var wrong = Overlong(overlong);
        if (days.Count == 0) return Chart.Nothing((overlong > 0 ? "No other sleep recorded in this time." : "No sleep recorded in this time.") + wrong);
        IReadOnlyList<string> columns = ["Day", "Night", "Daytime", "Total", "Longest"];
        List<IReadOnlyList<string>> rows = Rows(days, (_, d) => [Household.Span(d.NightMinutes), Household.Span(d.DayMinutes), Household.Span(d.NightMinutes + d.DayMinutes), Household.Span(d.LongestSleepMinutes)]);
        const string Belongs = "A sleep belongs to the day it ended. ";
        if (at.View == "hours")
        {
            return new(MostlyAsleep(answer.AsleepByHour), "How much of each hour was slept, on a usual day in this time. Today isn't in it until it's over." + wrong,
                [new Plot("Asleep, by hour", "%", ["Asleep"]) { Colours = ["sleep"], Slots = [.. answer.AsleepByHour.Select((share, hour) => new PlotSlot($"{hour:00}:00 to {(hour + 1) % 24:00}:00: asleep {share * 100:0}%", [share * 100]))], Bottom = Hours, To = 100, Step = 25 }],
                ["Hour", "Asleep"], [.. answer.AsleepByHour.Select((share, hour) => (IReadOnlyList<string>)[$"{hour:00}:00", $"{share * 100:0}%"])]);
        }

        return at.View == "longest"
            ? new($"{Span(Mean(days, d => d.LongestSleepMinutes))} at the longest", Belongs + Average + wrong,
                [new Plot("Longest sleep", "hours", ["Longest sleep"]) { Colours = ["sleep"], Slots = Slots(at, days, [("", d => d.LongestSleepMinutes / 60d)], v => $"longest {Span(v[0] * 60)}"), Bottom = Dates(at) }.Scaled()], columns, rows)
            : new($"{Span(Mean(days, d => d.NightMinutes + d.DayMinutes))} a day", $"Night is a sleep begun from 18:00 to before 06:00. {Belongs}{Average}{wrong}",
                [
                    new Plot("Sleep", "hours", ["Night", "Day"])
                    {
                        Colours = ["night", "nap"], Bottom = Dates(at), Slots = Slots(at, days, [("night", d => d.NightMinutes / 60d), ("nap", d => d.DayMinutes / 60d)], v => $"{Span(v.Sum() * 60)}: night {Span(v[0] * 60)}, day {Span(v[1] * 60)}"),
                        Lines = Running(at, wide, d => ((at.Shows("night") ? d.NightMinutes : 0) + (at.Shows("nap") ? d.DayMinutes : 0)) / 60d),
                    }.Scaled(),
                ], [.. columns, .. RunningColumn(at)], Rows(days, (day, d) => [Household.Span(d.NightMinutes), Household.Span(d.DayMinutes), Household.Span(d.NightMinutes + d.DayMinutes), Household.Span(d.LongestSleepMinutes), .. RunningCell(at, wide, day, d => d.NightMinutes + d.DayMinutes, Span)]))
            { Parts = [Bar("night", "Night"), Bar("nap", "Day"), .. RunningPart(at)] };
    }

    /// <summary>More than a day without a feed is more likely days nobody wrote down.</summary>
    private static string LeftOut(int gaps) => gaps > 0 ? $" {Words.Count(gaps, "gap", "gaps")} of more than a day {(gaps == 1 ? "is" : "are")} left out, as feeds may not have been written down." : "";

    private static string Overlong(int sleeps) => sleeps > 0 ? $" {Words.Count(sleeps, "sleep is", "sleeps are")} down as longer than a day, so {(sleeps == 1 ? "isn't" : "aren't")} counted: one of the times must be wrong." : "";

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
        var (days, _) = await DaysAsync(at, d => d.Wet + d.Dirty > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No nappies recorded in this time.");
        List<Plot> plots = [];
        // Beside each other, as the family's app has them. Over many days the bars would be too thin, so each has a plot.
        if (at.Days <= 31 && at.Shows("wet") && at.Shows("dirty"))
        {
            plots.Add(new Plot("Wet and dirty", "nappies", ["Wet", "Dirty"])
            {
                Colours = ["wet", "dirty"], Side = true, Bottom = Dates(at), Limit = at.Shows("least") ? (5, "5 wet") : null, Whole = true,
                Slots = Slots(at, days, [("wet", d => d.Wet), ("dirty", d => d.Dirty)], v => $"{v[0]:0.#} wet, {v[1]:0.#} dirty"),
            }.Scaled());
        }
        else if (at.Shows("wet")) plots.Add(new Plot("Wet", "nappies", ["Wet"]) { Colours = ["wet"], Slots = Slots(at, days, [("", d => d.Wet)], v => $"{v[0]:0.#} wet"), Bottom = Dates(at), Limit = at.Shows("least") ? (5, "5 wet") : null, Whole = true }.Scaled());
        if (plots.All(p => p.Name != "Wet and dirty") && at.Shows("dirty")) plots.Add(new Plot("Dirty", "nappies", ["Dirty"]) { Colours = ["dirty"], Slots = Slots(at, days, [("", d => d.Dirty)], v => $"{v[0]:0.#} dirty"), Bottom = Dates(at), Whole = true }.Scaled());
        return new($"{Mean(days, d => d.Wet):0.#} wet and {Mean(days, d => d.Dirty):0.#} dirty a day",
            Average + " The bars count every wet nappy, small ones too. From the fifth day, at least 5 heavy disposables or 6 very wet cloth nappies in 24 hours is usual for a baby fed only on breast milk. Ask a nurse or doctor about fewer.",
            plots, ["Day", "Wet", "Dirty", "Total"], Rows(days, (_, d) => [$"{d.Wet}", $"{d.Dirty}", $"{d.Wet + d.Dirty}"]))
        { Parts = [Bar("wet", "Wet"), Bar("dirty", "Dirty"), new("least", "5 wet a day", "dashes")] };
    }

    private async Task<Chart> MedicinesAsync(ChartAt at, CancellationToken ct)
    {
        var medicines = (await api.ChartDosesAsync(at.First, at.Last, home.Zone.Id, ct)).Medicines;
        if (medicines.Count == 0) return Chart.Nothing("No medicines given in this time.");
        var over = medicines.Where(m => m.HasMaxDoses).SelectMany(m => m.Days.Where(d => d.MostInPeriod > m.MaxDoses)).Count();
        return new(over > 0 ? $"More than allowed on {Words.Count(over, "day", "days")}" : Words.Count(medicines.Sum(m => m.Days.Sum(d => d.Doses)), "dose", "doses"),
            "Each bar is the most given in any one period of the medicine's own rule, which can take in the day before. The rules are as they're set now." + (at.Weekly ? " A bar is the most in its week." : ""),
            [
                .. medicines.Where(m => at.Shows(PartOf(m))).Select(m =>
                {
                    var days = m.Days.ToDictionary(d => Day(d.Date));
                    return new Plot(m.Name, $"doses in {m.PeriodHours}h", ["Doses"])
                    {
                        Colours = ["dose"],
                        Slots = [.. Buckets(at).Select(b => days.Where(d => d.Key >= b.First && d.Key <= b.Last).Select(d => d.Value).ToList() is { Count: > 0 } given
                            ? new PlotSlot($"{b.Name}: at most {given.Max(d => d.MostInPeriod)} in {m.PeriodHours}h{(m.HasMaxDoses ? $", {m.MaxDoses} allowed" : "")}", [given.Max(d => d.MostInPeriod)]) : new PlotSlot($"{b.Name}: none given", null))],
                        Bottom = Dates(at), Limit = m.HasMaxDoses && at.Shows("most") ? (m.MaxDoses, $"{m.MaxDoses} allowed") : null, Whole = true,
                    }.Scaled();
                }),
            ], ["Day", "Medicine", "Doses that day", "Most in one period"],
            [.. medicines.SelectMany(m => m.Days.Select(d => (d, m))).OrderByDescending(r => r.d.Date, StringComparer.Ordinal).Select(r => (IReadOnlyList<string>)[Date(Day(r.d.Date)), r.m.Name, $"{r.d.Doses}", $"{r.d.MostInPeriod} in {r.m.PeriodHours}h{(r.m.HasMaxDoses ? $" of {r.m.MaxDoses}" : "")}"])])
        { Parts = [.. medicines.Select(m => Bar(PartOf(m), m.Name, "dose")), .. medicines.Any(m => m.HasMaxDoses) ? [new ChartPart("most", "Most allowed", "dashes")] : (ChartPart[])[]] };

        static string PartOf(MedicineDoses m) => $"m{m.MedicineId}";
    }

    private async Task<Chart> TemperatureAsync(ChartAt at, CancellationToken ct)
    {
        var (from, to) = Instants(at);
        var taken = (await AllAsync<ListMeasurementsResponse, Measurement>("measurements", from, to, l => l.Measurements, ct)).Where(m => m.HasTemperatureC).ToList();
        if (taken.Count == 0) return Chart.Nothing("No temperatures recorded in this time.");
        var points = taken.Select(m => new PlotPoint((m.Time.ToDateTime() - from) / (to - from), m.TemperatureC, $"{Moment(m.Time)}: {m.TemperatureC:0.0} °C")).ToList();
        var highest = taken.MaxBy(m => m.TemperatureC)!;
        return new($"{highest.TemperatureC:0.0} °C at the highest", $"On {Moment(highest.Time)}. A fever is 38 °C or more. A baby under 3 months with one needs a doctor straight away.",
            [
                new Plot("Temperature", "°C", ["Temperature"])
                {
                    Colours = ["measurement"], Dots = points, Measured = at.Shows("line") ? [new(points)] : [], Bottom = Along(at, from, to), Limit = at.Shows("fever") ? (38, "38 °C") : null,
                }.Scaled(fromNought: false, least: 38.5),
            ],
            ["When", "°C", "Taken"], [.. Enumerable.Reverse(taken).Select(m => (IReadOnlyList<string>)[Moment(m.Time), $"{m.TemperatureC:0.0}", Taken(m.TemperatureSite)])])
        {
            Parts = [new("line", "Joined up", "line", "measurement"), new("fever", "Fever, 38 °C", "dashes")],
            Sums = [("Readings", $"{taken.Count}"), ("Average", $"{taken.Average(m => m.TemperatureC):0.0} °C"), ("Lowest", $"{taken.Min(m => m.TemperatureC):0.0} °C")],
        };

        static string Taken(TemperatureSite site) => site switch { TemperatureSite.Mouth => "Mouth", TemperatureSite.Ear => "Ear", TemperatureSite.Forehead => "Forehead", TemperatureSite.Bottom => "Bottom", TemperatureSite.NoContact => "No contact", TemperatureSite.UnderArm => "Under the arm", _ => "–" };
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
        var shown = Sizes.Where(s => growth.Points.Any(p => p.Measure == s.Item1)).Select(s => Bar(s.Item2.Split(' ')[^1].ToLowerInvariant(), s.Item2, "measurement")).ToList();
        foreach (var (measure, name, unit) in Sizes)
        {
            var points = growth.Points.Where(p => p.Measure == measure && (!aged || p.AgeMonths >= 0 && p.AgeMonths <= months)).ToList();
            if (points.Count == 0 || !at.Shows(name.Split(' ')[^1].ToLowerInvariant())) continue;
            var (from, to) = (points[0].Time.ToDateTime(), points[^1].Time.ToDateTime());
            // One alone goes in the middle.
            double Across(GrowthPoint p) => aged ? p.AgeMonths / months : to > from ? (p.Time.ToDateTime() - from) / (to - from) : 0.5;
            var dots = points.Select(p => new PlotPoint(Across(p), p.Figure, $"{Moment(p.Time)}: {Size(p)}")).ToList();
            plots.Add(new Plot(name, unit, [name])
            {
                Colours = ["measurement"],
                Lines = !at.Shows("curves") ? [] : [.. growth.Curves.Where(c => c.Measure == measure).Select(c => new PlotLine([.. c.AgesMonths.Zip(c.Figures).Where(p => p.First <= months).Select(p => new PlotPoint(p.First / months, p.Second))], Ordinal(c.Percentile), c.Percentile == 50))],
                Measured = [new(dots)], Dots = dots,
                Bottom = aged ? [.. Enumerable.Range(0, months / (months / 6) + 1).Select(n => (n / 6d, n == 6 ? $"{months} mo" : $"{n * months / 6}"))]
                    : to > from ? [(0, Short(home.Local(points[0].Time))), (1, Short(home.Local(points[^1].Time)))] : [(0.5, Short(home.Local(points[0].Time)))],
            }.Scaled(fromNought: false));
        }

        var later = aged ? growth.Points.Count(p => p.AgeMonths > months) : 0;
        var left = later > 0 ? months == 24 ? $" The standards here stop at 2 years, so {later} later {(later == 1 ? "is" : "are")} only in the figures below." : $" {later} later {(later == 1 ? "is" : "are")} in a longer range."
            : plots.Count == 0 && !shown.Any(m => at.Shows(m.Id)) ? "" : plots.Count == 0 ? " Nothing was measured in this time." : "";
        var latest = growth.Points.GroupBy(p => p.Measure).Select(g => g.Last()).OrderBy(p => p.Measure).ToList();
        return new(Size(latest[0]), about + left, plots, ["When", "What", "Figure", "Percentile"],
            [.. growth.Points.Reverse().Select(p => (IReadOnlyList<string>)[Moment(p.Time), Sizes.First(s => s.Item1 == p.Measure).Item2, Figure(p), p.HasPercentile ? Percentile(p) : "–"])]) { Range = range, Parts = [.. shown, .. growth.Curves.Count > 0 ? [new ChartPart("curves", "WHO lines", "line")] : (ChartPart[])[]] };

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
                new Plot("Different foods", "foods", ["Allergens", "Other foods"])
                {
                    Colours = ["allergens", "foods"], Bottom = bottom, Whole = true,
                    Slots = [.. all.Select(w => weeks.TryGetValue(w, out var had) && had.Foods > 0 ? new PlotSlot($"Week of {Short(w)}: {Words.Count(had.Foods, "food", "foods")}, {Words.Count(had.Allergens, "allergen", "allergens")}", [at.Shows("allergens") ? had.Allergens : 0, at.Shows("foods") ? had.Foods - had.Allergens : 0]) : new PlotSlot($"Week of {Short(w)}: nothing recorded", null))],
                }.Scaled(),
                .. at.Shows("reactions") ? [new Plot("Reactions", "reactions", ["Reactions"]) { Colours = ["reaction"], Slots = [.. all.Select(w => weeks.TryGetValue(w, out var had) && had.Reactions > 0 ? new PlotSlot($"Week of {Short(w)}: {Words.Count(had.Reactions, "reaction", "reactions")}", [had.Reactions]) : new PlotSlot($"Week of {Short(w)}: no reactions", null))], Bottom = bottom, Whole = true }.Scaled(least: 2)] : (Plot[])[],
            ], ["Week from", "Foods", "Allergens", "Reactions"], [.. weeks.OrderByDescending(w => w.Key).Select(w => (IReadOnlyList<string>)[Date(w.Key), $"{w.Value.Foods}", $"{w.Value.Allergens}", $"{w.Value.Reactions}"])])
        { Parts = [Bar("allergens", "Allergens"), Bar("foods", "Other foods"), Bar("reactions", "Reactions", "reaction")] };
    }

    private async Task<Chart> NurseryAsync(ChartAt at, CancellationToken ct)
    {
        // The last 24 hours go back into yesterday. A day before today is from its midnight.
        var lately = at.Lately(home.Today);
        var room = await api.ChartRoomAsync(lately ? at.First.AddDays(-1) : at.First, at.Last, home.Zone.Id, ct);
        if (room.Sensor.Length == 0) return Chart.Nothing("No sensor is chosen for the nursery.");
        var (from, to) = lately ? (home.UtcNow.AddDays(-1), home.UtcNow) : Instants(at);
        var temperatures = room.Temperatures.Where(t => t.Time.ToDateTime() >= from).ToList();
        if (temperatures.Count == 0) return Chart.Nothing("Nothing from the nursery's sensor in this time.");
        // Where the sensor was silent the line breaks.
        var lines = new List<List<PlotPoint>>();
        RoomTemperature? last = null;
        foreach (var t in temperatures)
        {
            if (last is null || (t.Time.ToDateTime() - last.Time.ToDateTime()).TotalMinutes > 3 * room.MinutesEach) lines.Add([]);
            lines[^1].Add(new((t.Time.ToDateTime() - from) / (to - from), t.TemperatureC, $"{Moment(t.Time)}: {t.TemperatureC:0.0} °C"));
            last = t;
        }

        return new($"{last!.TemperatureC:0.0} °C", $"{room.Sensor}, {Moment(last.Time)}. Each point is the average of {(room.MinutesEach < 60 ? $"{room.MinutesEach} minutes" : Words.Count(room.MinutesEach / 60, "hour", "hours"))}.",
            [new Plot("Nursery", "°C", ["Nursery"]) { Colours = ["room"], Measured = [.. lines.Select(l => new PlotLine(l))], Bottom = Along(at, from, to) }.Scaled(fromNought: false)],
            ["When", "°C", "Lowest", "Highest", "Readings"], [.. Enumerable.Reverse(temperatures).Select(t => (IReadOnlyList<string>)[Moment(t.Time), $"{t.TemperatureC:0.0}", $"{t.LowestC:0.0}", $"{t.HighestC:0.0}", $"{t.Readings}"])])
        {
            // Of what was read, not of the averages: six hours' average hides a cold hour.
            Sums = [("Average", $"{temperatures.Sum(t => t.TemperatureC * t.Readings) / temperatures.Sum(t => t.Readings):0.0} °C"), ("Lowest", $"{temperatures.Min(t => t.LowestC):0.0} °C"), ("Highest", $"{temperatures.Max(t => t.HighestC):0.0} °C")],
        };
    }

    /// <summary>What's along the bottom of points in time: a day's hours, or dates.</summary>
    private List<(double, string)> Along(ChartAt at, DateTime from, DateTime to) => at.Days == 1 ? Clock(from, to) : Dates(at, points: true);

    /// <summary>Every six hours of the clock between two instants. Some zones are half an hour from the rest.</summary>
    private List<(double, string)> Clock(DateTime from, DateTime to)
    {
        var step = TimeSpan.FromMinutes(15);
        var first = new DateTime((from.Ticks + step.Ticks - 1) / step.Ticks * step.Ticks, DateTimeKind.Utc);
        return [.. Enumerable.Range(0, (int)((to - first) / step) + 1).Select(n => first + n * step).Where(t => LocalTimes.ToLocal(t, home.Zone).TimeOfDay is { Minutes: 0, Hours: var hour } && hour % 6 == 0).Select(t => ((t - from) / (to - from), LocalTimes.ToLocal(t, home.Zone).ToString("HH:mm", CultureInfo.InvariantCulture)))];
    }

    // What several share.

    private const string Average = "An average of the full days with any recorded.";

    private static ChartPart Bar(string id, string name, string? colour = null) => new(id, name, "block", colour ?? id);

    /// <summary>The days asked for, and with the six before, which the average of the last seven needs.</summary>
    private async Task<(Dictionary<DateOnly, ChartDay> Days, Dictionary<DateOnly, ChartDay> Wide)> DaysAsync(ChartAt at, Func<ChartDay, bool> counts, CancellationToken ct)
    {
        var wide = ByDate((await api.ChartDaysAsync(Wide(at), at.Last, home.Zone.Id, ct)).Days.Where(counts));
        return (Within(at, wide), wide);
    }

    private static DateOnly Wide(ChartAt at) => at.Weekly ? at.First : at.First.AddDays(-6);
    private static Dictionary<DateOnly, ChartDay> Within(ChartAt at, Dictionary<DateOnly, ChartDay> days) => days.Where(d => d.Key >= at.First).ToDictionary();

    // The average line. A bar for a week is an average already, so has none.

    private const string Running7 = "average";
    private static IReadOnlyList<ChartPart> RunningPart(ChartAt at) => at.Weekly ? [] : [new(Running7, "7-day average", "dashes")];
    private static IReadOnlyList<string> RunningColumn(ChartAt at) => at.Weekly ? [] : ["7-day average"];
    private IReadOnlyList<string> RunningCell(ChartAt at, Dictionary<DateOnly, ChartDay> wide, DateOnly day, Func<ChartDay, double> figure, Func<double, string> say) => at.Weekly ? [] : [Last7(wide, day, figure) is { } mean ? say(mean) : "–"];

    /// <summary>Of the seven days up to this one, those with any. Today isn't over, so has none.</summary>
    private double? Last7(Dictionary<DateOnly, ChartDay> wide, DateOnly day, Func<ChartDay, double> figure) =>
        day < home.Today && Enumerable.Range(0, 7).Select(n => wide.GetValueOrDefault(day.AddDays(-n))).OfType<ChartDay>().Select(figure).ToList() is { Count: > 0 } its ? its.Average() : null;

    private List<PlotLine> Running(ChartAt at, Dictionary<DateOnly, ChartDay> wide, Func<ChartDay, double> figure)
    {
        if (at.Weekly || !at.Shows(Running7)) return [];
        // Where a whole week has nothing the line breaks.
        var lines = new List<List<PlotPoint>> { new() };
        for (var n = 0; n < at.Days; n++)
        {
            if (Last7(wide, at.First.AddDays(n), figure) is { } mean) lines[^1].Add(new((n + 0.5) / at.Days, mean));
            else if (lines[^1].Count > 0) lines.Add([]);
        }

        return [.. lines.Where(l => l.Count > 0).Select(l => new PlotLine(l))];
    }

    private static Dictionary<DateOnly, ChartDay> ByDate(IEnumerable<ChartDay> days) => days.ToDictionary(d => Day(d.Date));

    /// <summary>The days that are over, or today when it's all there is.</summary>
    private List<ChartDay> Whole(Dictionary<DateOnly, ChartDay> days) => days.Where(d => d.Key < home.Today).Select(d => d.Value).ToList() is { Count: > 0 } over ? over : [.. days.Values];
    private double Mean(Dictionary<DateOnly, ChartDay> days, Func<ChartDay, double> figure) => Whole(days).Average(figure);

    /// <summary>A day each, or of many a week each, which is then the average of its days.</summary>
    private List<(DateOnly First, DateOnly Last, string Name)> Buckets(ChartAt at) => at.Weekly
        ? [.. Enumerable.Range(0, (at.Days + 6) / 7).Select(n => at.First.AddDays(7 * n)).Select(d => (d, d.AddDays(6) < at.Last ? d.AddDays(6) : at.Last, $"Week of {Short(d)}"))]
        : [.. Enumerable.Range(0, at.Days).Select(n => at.First.AddDays(n)).Select(d => (d, d, d == home.Today ? "Today so far" : d.ToString("ddd d MMM", CultureInfo.InvariantCulture)))];

    /// <summary>What's turned off is drawn as nothing, and still said. A figure with no part is only said.</summary>
    private List<PlotSlot> Slots(ChartAt at, Dictionary<DateOnly, ChartDay> days, IReadOnlyList<(string? Part, Func<ChartDay, double> Of)> figures, Func<IReadOnlyList<double>, string> say) =>
    [
        .. Buckets(at).Select(b =>
        {
            var its = days.Where(d => d.Key >= b.First && d.Key <= b.Last && (!at.Weekly || d.Key < home.Today)).Select(d => d.Value).ToList();
            if (its.Count == 0) return new PlotSlot($"{b.Name}: nothing recorded", null);
            var values = figures.Select(f => its.Average(f.Of)).ToList();
            return new PlotSlot($"{b.Name}: {say(values)}{(at.Weekly ? " a day" : "")}", [.. figures.Zip(values).Where(f => f.First.Part is not null).Select(f => at.Shows(f.First.Part!) ? f.Second : 0)]);
        }),
    ];

    /// <summary>A few dates along the bottom. Bars are named at their middle, and points at the start of the day.</summary>
    private static List<(double, string)> Dates(ChartAt at, bool points = false)
    {
        var days = at.Weekly ? 7 : 1;
        var count = (at.Days + days - 1) / days;
        var each = count <= 7 ? 1 : (int)Math.Ceiling(count / 4.3);
        return [.. Enumerable.Range(0, count).Where(n => n % each == 0).Select(n => (points ? (double)n * days / at.Days : (n + 0.5) / count, at.First.AddDays(n * days).ToString(at.Days <= 7 ? "ddd" : "d MMM", CultureInfo.InvariantCulture)))];
    }

    private static List<IReadOnlyList<string>> Rows(Dictionary<DateOnly, ChartDay> days, Func<DateOnly, ChartDay, string[]> cells) => [.. days.OrderByDescending(d => d.Key).Select(d => (IReadOnlyList<string>)[Date(d.Key), .. cells(d.Key, d.Value)])];

    private (DateTime From, DateTime To) Instants(ChartAt at) => (LocalTimes.StartOf(at.First, home.Zone), LocalTimes.StartOf(at.Last.AddDays(1), home.Zone));
    private static DateOnly Day(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Date(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string Short(DateOnly day) => day.ToString("d MMM", CultureInfo.InvariantCulture);
    private static string Short(DateTime at) => Short(DateOnly.FromDateTime(at));
    private string Moment(Google.Protobuf.WellKnownTypes.Timestamp at) => home.Local(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    private static string Span(double minutes) => Household.Span((int)Math.Round(minutes));
    private static string Ordinal(int n) => n + (n % 100 is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
}
