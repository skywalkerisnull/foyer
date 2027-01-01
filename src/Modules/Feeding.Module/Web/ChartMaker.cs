using System.Globalization;
using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>Turns the API's figures into charts. A day with nothing recorded is a gap, and today isn't in an average, as it isn't over.</summary>
public sealed partial class ChartMaker(FeedingClient api, Household home, Ways ways, IWeeks starts)
{
    public async Task<Chart> MakeAsync(ChartAt at, CancellationToken ct)
    {
        if (at is { Range: ChartAt.Ever, ByAge: false }) at = at with { Since = await FirstAsync(at, ct) };
        return await OfAsync(at, ct) with { Since = at.Since };
    }

    private Task<Chart> OfAsync(ChartAt at, CancellationToken ct) => at.Name switch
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
        // Other milk is its own line, never added to the rest, and only where there is some.
        var other = days.Values.Any(d => d.OtherMilkFeeds > 0);
        var chart = new Chart($"{Mean(days, d => d.EbmMl + d.FormulaMl):0} mL a day",
            Average + (unmeasured > 0 ? $" {Words.Count(unmeasured, "feed has", "feeds have")} no amount, and {(unmeasured == 1 ? "isn't" : "aren't")} counted." : "")
            + (unreadable > 0 ? $" {Words.Count(unreadable, "feed has", "feeds have")} an amount that can't be read as a number, and {(unreadable == 1 ? "isn't" : "aren't")} counted." : ""),
            [
                new Plot("Milk by bottle", "mL", ["Expressed", "Formula"])
                {
                    Colours = ["ebm", "formula"], Side = at.View == "side", Bottom = Dates(at),
                    Slots = Slots(at, days, [("ebm", d => d.EbmMl), ("formula", d => d.FormulaMl)], v => $"{v.Sum():0} mL: {v[0]:0} expressed, {v[1]:0} formula"),
                    Lines = Running(at, wide, d => (at.Shows("ebm") ? d.EbmMl : 0) + (at.Shows("formula") ? d.FormulaMl : 0), "ebm", "formula"),
                }.Scaled(least: 100),
            ],
            ["Day", "Expressed, mL", "Formula, mL", "Total, mL", .. RunningColumn(at)], Rows(days, (day, d) => [$"{d.EbmMl}", $"{d.FormulaMl}", $"{d.EbmMl + d.FormulaMl}", .. RunningCell(at, wide, day, d => d.EbmMl + d.FormulaMl, n => $"{n:0}")]))
        { Parts = [Bar("ebm", "Expressed"), Bar("formula", "Formula"), .. RunningPart(at)] };
        if (!other) return chart;
        return chart with
        {
            About = chart.About + " Other milk has a chart of its own below.",
            Plots = [.. chart.Plots, new Plot("Other milk", "mL", ["Other milk"]) { Colours = ["other"], Bottom = Dates(at), Slots = Slots(at, days, [("", d => d.OtherMilkMl)], v => $"{v[0]:0} mL of other milk") }.Scaled(least: 100)],
        };
    }

    private async Task<Chart> FeedsAsync(ChartAt at, CancellationToken ct)
    {
        if (at.View == "gaps") return await EachGapAsync(at, ct);
        if (at.View == "clock") return await FeedClockAsync(at, ct);
        var (days, wide) = await DaysAsync(at, d => d.Feeds > 0, ct);
        if (days.Count == 0) return Chart.Nothing("No feeds recorded in this time.");
        if (at.View == "count")
        {
            var other = days.Values.Any(d => d.OtherMilkFeeds > 0);
            var both = days.Values.Any(d => d.BreastFeeds + d.EbmFeeds + d.FormulaFeeds + d.OtherMilkFeeds > d.Feeds) ? " A feed of more than one kind is in the bar once for each." : "";
            var counted = new Chart($"{Mean(days, d => d.Feeds):0.#} feeds a day", Average + both,
                [
                    new Plot("Feeds", "feeds", ["Breast", "Expressed", "Formula"])
                    {
                        Colours = MilkColours, Bottom = Dates(at), Whole = true,
                        Slots = Slots(at, days, [("breast", d => d.BreastFeeds), ("ebm", d => d.EbmFeeds), ("formula", d => d.FormulaFeeds), (null, d => d.Feeds)], v => $"{v[3]:0.#} feeds: {v[0]:0.#} breast, {v[1]:0.#} expressed, {v[2]:0.#} formula"),
                        Lines = Running(at, wide, await CountShownAsync(at, wide, ct), "breast", "ebm", "formula"),
                    }.Scaled(),
                ], ["Day", "Feeds", "Breast", "Expressed", "Formula", "Usually apart", .. RunningColumn(at)],
                Rows(days, (day, d) => [$"{d.Feeds}", $"{d.BreastFeeds}", $"{d.EbmFeeds}", $"{d.FormulaFeeds}", Apart(d), .. RunningCell(at, wide, day, d => d.Feeds, n => $"{n:0.#}")]))
            { Parts = [Bar("breast", "Breast"), Bar("ebm", "Expressed"), Bar("formula", "Formula"), .. RunningPart(at)] };
            if (!other) return counted;
            return counted with
            {
                Plots = [.. counted.Plots, new Plot("Other milk", "feeds", ["Other milk"]) { Colours = ["other"], Bottom = Dates(at), Whole = true, Slots = Slots(at, days, [("", d => d.OtherMilkFeeds)], v => $"{v[0]:0.#} feeds of other milk") }.Scaled()],
            };
        }

        var apart = days.Where(d => d.Value.HasUsualGapMinutes).ToDictionary();
        var left = LeftOut(days.Values.Sum(d => d.LongGaps));
        if (apart.Count == 0) return Chart.Nothing("Two feeds are needed to say how far apart they are." + left);
        return new($"{Span(Mean(apart, d => d.UsualGapMinutes))} apart", "The middle one of each day's gaps, from the start of one feed to the start of the next. " + Average + left,
            [new Plot("Usual time between feeds", "hours", ["Hours apart"]) { Slots = Slots(at, apart, [("", d => d.UsualGapMinutes / 60d)], v => $"{Span(v[0] * 60)} apart"), Bottom = Dates(at) }.Scaled()],
            ["Day", "Usually apart", "Feeds"], Rows(days, (_, d) => [Apart(d), $"{d.Feeds}"]));

        static string Apart(ChartDay d) => d.HasUsualGapMinutes ? Household.Span(d.UsualGapMinutes) : "–";
    }

    /// <summary>A day's feeds with any of the kinds that are shown. One of two kinds is one feed, as it is in the headline.</summary>
    private async Task<Func<ChartDay, double>> CountShownAsync(ChartAt at, Dictionary<DateOnly, ChartDay> wide, CancellationToken ct)
    {
        var (breast, ebm, formula) = (at.Shows("breast"), at.Shows("ebm"), at.Shows("formula"));
        if (breast && ebm && formula) return d => d.Feeds;
        // Two kinds of the three: a day's figures don't say how many feeds were both, so where some were, the feeds themselves are asked for.
        if ((breast ? 1 : 0) + (ebm ? 1 : 0) + (formula ? 1 : 0) == 2 && !at.Weekly && at.Shows(Running7) && wide.Values.Any(d => d.BreastFeeds + d.EbmFeeds + d.FormulaFeeds > d.Feeds))
        {
            var feeds = await FeedsAsync(LocalTimes.StartOf(Wide(at), home.Zone), LocalTimes.StartOf(at.Last.AddDays(1), home.Zone), ct);
            var counts = feeds.Where(f => breast && f.Breast || ebm && f.Ebm || formula && f.Formula).CountBy(f => DateOnly.FromDateTime(home.Local(f.Time))).ToDictionary();
            return d => counts.GetValueOrDefault(Day(d.Date));
        }

        return d => (breast ? d.BreastFeeds : 0) + (ebm ? d.EbmFeeds : 0) + (formula ? d.FormulaFeeds : 0);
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
        var answer = await EveryDayAsync(at.View == "total" ? Wide(at) : at.First, at.Last, ct);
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

        var night = ways.Night(await api.WhoseAsync());
        return at.View == "longest"
            ? new($"{Span(Mean(days, d => d.LongestSleepMinutes))} at the longest", Belongs + Average + wrong,
                [new Plot("Longest sleep", "hours", ["Longest sleep"]) { Colours = ["sleep"], Slots = Slots(at, days, [("", d => d.LongestSleepMinutes / 60d)], v => $"longest {Span(v[0] * 60)}"), Bottom = Dates(at) }.Scaled()], columns, rows)
            : new($"{Span(Mean(days, d => d.NightMinutes + d.DayMinutes))} a day", $"Night is a sleep begun from {night.Starts:HH:mm} to before {night.Ends:HH:mm}. {Belongs}{Average}{wrong}",
                [
                    new Plot("Sleep", "hours", ["Night", "Day"])
                    {
                        Colours = ["night", "nap"], Bottom = Dates(at), Slots = Slots(at, days, [("night", d => d.NightMinutes / 60d), ("nap", d => d.DayMinutes / 60d)], v => $"{Span(v.Sum() * 60)}: night {Span(v[0] * 60)}, day {Span(v[1] * 60)}"),
                        Lines = Running(at, wide, d => ((at.Shows("night") ? d.NightMinutes : 0) + (at.Shows("nap") ? d.DayMinutes : 0)) / 60d, "night", "nap"),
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
                Colours = ["wet", "dirty"], Side = true, Bottom = Dates(at), Limits = at.Shows("least") ? [(5, "5 wet")] : [], Whole = true,
                Slots = Slots(at, days, [("wet", d => d.Wet), ("dirty", d => d.Dirty)], v => $"{v[0]:0.#} wet, {v[1]:0.#} dirty"),
            }.Scaled());
        }
        else if (at.Shows("wet")) plots.Add(new Plot("Wet", "nappies", ["Wet"]) { Colours = ["wet"], Slots = Slots(at, days, [("", d => d.Wet)], v => $"{v[0]:0.#} wet"), Bottom = Dates(at), Limits = at.Shows("least") ? [(5, "5 wet")] : [], Whole = true }.Scaled());
        if (plots.All(p => p.Name != "Wet and dirty") && at.Shows("dirty")) plots.Add(new Plot("Dirty", "nappies", ["Dirty"]) { Colours = ["dirty"], Slots = Slots(at, days, [("", d => d.Dirty)], v => $"{v[0]:0.#} dirty"), Bottom = Dates(at), Whole = true }.Scaled());
        return new($"{Mean(days, d => d.Wet):0.#} wet and {Mean(days, d => d.Dirty):0.#} dirty a day",
            Average + " The bars count every wet nappy, small ones too. From the fifth day, at least 5 heavy disposables or 6 very wet cloth nappies in 24 hours is usual for a baby fed only on breast milk. Ask a nurse or doctor about fewer.",
            plots, ["Day", "Wet", "Dirty", "Total"], Rows(days, (_, d) => [$"{d.Wet}", $"{d.Dirty}", $"{d.Wet + d.Dirty}"]))
        { Parts = [Bar("wet", "Wet"), Bar("dirty", "Dirty"), new("least", "5 wet a day", "dashes")] };
    }

    private async Task<Chart> MedicinesAsync(ChartAt at, CancellationToken ct)
    {
        var medicines = await DosesAsync(at, ct);
        var household = await api.MedicinesAsync(ct);
        var active = household.Count(m => m.Active);
        if (medicines.Count == 0) return Chart.Nothing("No medicines given in this time." + (active > 0 ? $" {Words.Count(active, "medicine is", "medicines are")} active." : ""));
        var over = medicines.Where(m => m.HasMaxDoses).SelectMany(m => m.Days.Where(d => d.MostInPeriod > m.MaxDoses)).Select(d => d.Date).Distinct().Count();
        var headline = over > 0 ? $"More than allowed on {Words.Count(over, "day", "days")}" : Words.Count(medicines.Sum(m => m.Days.Sum(d => d.Doses)), "dose", "doses");
        const string About = "Each bar is the most given in any one period of the medicine's own rule, which can take in the day before. The rules are as they're set now.";
        // The most of any in one period, of those that are shown.
        var busiest = medicines.Where(m => at.Shows(PartOf(m))).MaxBy(MostOf);
        IReadOnlyList<(string, string)> sums = [("Active medicines", $"{active}"), .. busiest is null ? [] : ((string, string)[])[("Busiest", $"{busiest.Name}, {MostOf(busiest)} in {busiest.PeriodHours}h")]];
        if (at.View == "all") return Together(at, medicines, household, headline, About, PartOf) with { Sums = sums };
        return new(headline, About + (at.Monthly ? " A bar is the most in its month." : at.Weekly ? " A bar is the most in its week." : ""),
            [
                .. medicines.Where(m => at.Shows(PartOf(m))).Select(m =>
                {
                    var days = m.Days.ToDictionary(d => Day(d.Date));
                    return new Plot(m.Name, $"doses in {m.PeriodHours}h", ["Doses"])
                    {
                        Colours = ["dose"],
                        Slots = [.. Buckets(at).Select(b => days.Where(d => d.Key >= b.First && d.Key <= b.Last).Select(d => d.Value).ToList() is { Count: > 0 } given
                            ? new PlotSlot($"{b.Name}: at most {given.Max(d => d.MostInPeriod)} in {m.PeriodHours}h{(m.HasMaxDoses ? $", {m.MaxDoses} allowed" : "")}", [given.Max(d => d.MostInPeriod)]) : new PlotSlot($"{b.Name}: none given", null))],
                        Bottom = Dates(at), Limits = m.HasMaxDoses && at.Shows("most") ? [(m.MaxDoses, $"{m.MaxDoses} allowed")] : [], Whole = true,
                    }.Scaled();
                }),
            ], ["Day", "Medicine", "Doses that day", "Most in one period"],
            [.. medicines.SelectMany(m => m.Days.Select(d => (d, m))).OrderByDescending(r => r.d.Date, StringComparer.Ordinal).Select(r => (IReadOnlyList<string>)[Dated(Day(r.d.Date)), r.m.Name, $"{r.d.Doses}", $"{r.d.MostInPeriod} in {r.m.PeriodHours}h{(r.m.HasMaxDoses ? $" of {r.m.MaxDoses}" : "")}"])])
        { Parts = [.. medicines.Select(m => Bar(PartOf(m), m.Name, "dose")), .. MostAllowed(medicines)], Sums = sums };

        static string PartOf(MedicineDoses m) => $"m{m.MedicineId}";
        static int MostOf(MedicineDoses m) => m.Days.Max(d => d.MostInPeriod);
    }

    private static IEnumerable<ChartPart> MostAllowed(IEnumerable<MedicineDoses> medicines) => medicines.Any(m => m.HasMaxDoses) ? [new("most", "Most allowed", "dashes")] : [];

    /// <summary>As many as can be told apart, by anyone: the colours k-med1 to k-med5.</summary>
    private const int MostTogether = 5;

    private Chart Together(ChartAt at, List<MedicineDoses> medicines, IReadOnlyList<Medicine> household, string headline, string about, Func<MedicineDoses, string> partOf)
    {
        var most = medicines.OrderByDescending(m => m.Days.Sum(d => d.Doses)).ThenBy(m => m.MedicineId).Take(MostTogether).ToHashSet();
        var (drawn, left) = (medicines.Where(most.Contains).ToList(), medicines.Where(m => !most.Contains(m)).Select(m => m.Name).ToList());
        // By its place among all the household's, so that a medicine keeps its colour whichever others were given, unless that one's taken.
        var places = household.Select(m => m.Id).Union(medicines.Select(m => m.MedicineId)).Order().ToList();
        var colours = new Dictionary<int, string>();
        foreach (var m in drawn.OrderBy(m => m.MedicineId))
            colours[m.MedicineId] = Enumerable.Range(places.IndexOf(m.MedicineId), MostTogether).Select(n => $"med{n % MostTogether + 1}").First(c => !colours.ContainsValue(c));

        var shown = drawn.Where(m => at.Shows(partOf(m))).Select(m => (Its: m, Days: m.Days.ToDictionary(d => Day(d.Date)))).ToList();
        // Said once, when it's the same for all of them.
        var hours = drawn.Select(m => m.PeriodHours).Distinct().ToList();
        // A bar for each medicine in every slot, so never more than a month's worth of slots.
        var span = at.Days <= 31 ? 1 : at.Days <= 31 * 7 ? 7 : 0;
        int? Given(Dictionary<DateOnly, DoseDay> days, DateOnly first, DateOnly last) => days.Where(d => d.Key >= first && d.Key <= last).Select(d => (int?)d.Value.MostInPeriod).Max();
        PlotSlot Slot((DateOnly First, DateOnly Last, string Name) b)
        {
            var figures = shown.Select(m => (m.Its, Most: Given(m.Days, b.First, b.Last))).ToList();
            return figures.All(f => f.Most is null) ? new($"{b.Name}: none given", null)
                : new($"{b.Name}: {string.Join(", ", figures.Where(f => f.Most is not null).Select(f => $"{f.Its.Name} {f.Most}{(f.Its.HasMaxDoses ? $" of {f.Its.MaxDoses}" : "")}{(hours.Count > 1 ? $" in {f.Its.PeriodHours}h" : "")}"))}", [.. figures.Select(f => (double)(f.Most ?? 0))]);
        }

        var by = medicines.Select(m => m.Days.ToDictionary(d => Day(d.Date))).ToList();
        return new(headline, about + (span == 0 ? " A bar is the most in its month." : span == 7 ? " A bar is the most in its week." : "")
            + (left.Count > 0 ? $" {string.Join(", ", left)} {(left.Count == 1 ? "is" : "are")} under One each: {MostTogether} is as many as can be told apart here." : ""),
            shown.Count == 0 ? [] :
            [
                new Plot("Most given in one period", hours.Count == 1 ? $"doses in {hours[0]}h" : "doses", [.. shown.Select(m => m.Its.Name)])
                {
                    Colours = [.. shown.Select(m => colours[m.Its.MedicineId])], Side = true, Whole = true, Bottom = Dates(at, span: span), Slots = [.. Buckets(at, span).Select(Slot)],
                    // Each has its own, and those with the same share a line.
                    Limits = at.Shows("most") ? [.. shown.Where(m => m.Its.HasMaxDoses).GroupBy(m => m.Its.MaxDoses).OrderBy(g => g.Key).Select(g => ((double)g.Key, $"{g.Key} allowed{(shown.Count > 1 ? $": {string.Join(", ", g.Select(m => m.Its.Name))}" : "")}"))] : [],
                }.Scaled(),
            ],
            ["Day", .. medicines.Select(m => $"{m.Name}, most in {m.PeriodHours}h")],
            [.. by.SelectMany(d => d.Keys).Distinct().OrderDescending().Select(day => (IReadOnlyList<string>)[Dated(day), .. by.Select(d => d.TryGetValue(day, out var its) ? $"{its.MostInPeriod}" : "–")])])
        { Parts = [.. drawn.Select(m => Bar(partOf(m), m.Name, colours[m.MedicineId])), .. MostAllowed(drawn)] };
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
                    Colours = ["measurement"], Dots = points, Measured = at.Shows("line") ? [new(points)] : [], Bottom = Along(at, from, to), Limits = at.Shows("fever") ? [(38, "38 °C")] : [],
                }.Scaled(fromNought: false, least: 39, lowest: 35),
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
            GrowthState.NoBirthDate => "Put the date of birth in Baby's details to see these by age, beside the WHO's standards.",
            GrowthState.NoSex => "Boys and girls have different standards. Say which in Baby's details to see them.",
            _ => $"{(at.View == "outer" ? "The lines are the WHO's 3rd, 15th, 50th, 85th and 97th percentiles" : "The 3rd, 50th and 97th percentiles are the WHO's. The 25th and 75th are worked out from its figures")}. A percentile is, of 100 healthy babies, how many are smaller. How a baby follows a line over time says more than which one it is. For one born early, ask a nurse about a corrected age.",
        };
        var aged = growth.State != GrowthState.NoBirthDate;
        // Unless one was chosen, the shortest that has the latest in it.
        var range = at.Range.Length > 0 ? at.Range : !aged ? "12" : growth.Points.Max(p => p.AgeMonths) switch { <= 6 => "6", <= 12 => "12", <= 24 => "24", _ => ChartAt.Ever };
        var months = range == ChartAt.Ever ? Math.Max(1, (int)Math.Ceiling(growth.Points.Max(p => p.AgeMonths) / 6)) * 6 : int.Parse(range, CultureInfo.InvariantCulture);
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
                Lines = !at.Shows("curves") ? [] : [.. Beside(growth.Curves.Where(c => c.Measure == measure).ToList(), at.View).Select(c => new PlotLine([.. c.AgesMonths.Zip(c.Figures).Where(p => p.First <= months).Select(p => new PlotPoint(p.First / months, p.Second))], Ordinal(c.Percentile), c.Percentile == 50))],
                Measured = [new(dots)], Dots = dots,
                Bottom = aged ? [.. Enumerable.Range(0, months / (months / 6) + 1).Select(n => (n / 6d, n == 6 ? $"{months} mo" : $"{n * months / 6}"))]
                    : to > from ? [(0, Short(home.Local(points[0].Time))), (1, Short(home.Local(points[^1].Time)))] : [(0.5, Short(home.Local(points[0].Time)))],
            }.Scaled(fromNought: false));
        }

        var later = aged ? growth.Points.Count(p => p.AgeMonths > months) : 0;
        var left = later > 0 ? $" {later} later {(later == 1 ? "is" : "are")} in a longer range." : months > 24 && growth.Curves.Count > 0 ? " The standards here stop at 2 years."
            : plots.Count == 0 && !shown.Any(m => at.Shows(m.Id)) ? "" : plots.Count == 0 ? " Nothing was measured in this time." : "";
        var latest = growth.Points.GroupBy(p => p.Measure).Select(g => g.Last()).OrderBy(p => p.Measure).ToList();
        // A row for each check-up, however many records it was put down in. What was measured twice in a day has a row each time.
        var measured = Sizes.Where(s => growth.Points.Any(p => p.Measure == s.Item1)).Select(s => (Which: s.Item1, Name: s.Item2, Unit: s.Item3, Ranked: growth.Points.Any(p => p.Measure == s.Item1 && p.HasPercentile))).ToList();
        var checks = growth.Points.GroupBy(p => DateOnly.FromDateTime(home.Local(p.Time)))
            .SelectMany(day => day.GroupBy(p => p.Measure).SelectMany(its => its.Select((p, n) => (p, n))).GroupBy(r => r.n, r => r.p)).OrderByDescending(row => row.Min(p => p.Time.ToDateTime()));
        return new(Size(latest[0]), about + left, plots, ["When", .. measured.SelectMany(m => (string[])[$"{m.Name}, {m.Unit}", .. m.Ranked ? [$"{m.Name}, percentile"] : (string[])[]])],
            [
                .. checks.Select(row => (IReadOnlyList<string>)
                [
                    Moment(row.MinBy(p => p.Time.ToDateTime())!.Time),
                    .. measured.SelectMany(m => row.FirstOrDefault(p => p.Measure == m.Which) is var p && m.Ranked ? (string[])[Bare(p), p is { HasPercentile: true } ? Percentile(p) : "–"] : [Bare(p)]),
                ]),
            ]) { Range = range, Parts = [.. shown, .. growth.Curves.Count > 0 ? [new ChartPart("curves", "WHO lines", "line")] : (ChartPart[])[]] };

        static string Bare(GrowthPoint? p) => p is null ? "–" : Words.Figure(Math.Round(p.Figure, 2));
        static string Figure(GrowthPoint p) => $"{Words.Figure(Math.Round(p.Figure, 2))} {Sizes.First(s => s.Item1 == p.Measure).Item3}";
        static string Percentile(GrowthPoint p) => p.Percentile < 1 ? "below the 1st" : p.Percentile > 99 ? "above the 99th" : Ordinal((int)Math.Round(p.Percentile));
        static string Size(GrowthPoint p) => Figure(p) + (p.HasPercentile ? $", {Percentile(p)} percentile" : "");
    }

    /// <summary>The lines to draw: always the WHO's 3rd, 50th and 97th, and the two chosen between them. The API gives the WHO's 15th and 85th; the 25th and 75th are ours, from those.</summary>
    private static IEnumerable<GrowthCurve> Beside(List<GrowthCurve> curves, string view)
    {
        GrowthCurve? Of(int percentile) => curves.Find(c => c.Percentile == percentile);
        if (view != "outer" && Of(25) is null && (Of(15), Of(50), Of(85)) is ({ } below, { } middle, { } above))
        {
            var quarters = below.Figures.Zip(middle.Figures, above.Figures).Select(f => Quarters(f.First, f.Second, f.Third)).ToList();
            curves =
            [
                .. curves, new() { Measure = middle.Measure, Percentile = 25, AgesMonths = { middle.AgesMonths }, Figures = { quarters.Select(q => q.Low) } },
                new() { Measure = middle.Measure, Percentile = 75, AgesMonths = { middle.AgesMonths }, Figures = { quarters.Select(q => q.High) } },
            ];
        }

        return curves.Where(c => c.Percentile is 3 or 50 or 97 || (view == "outer" ? c.Percentile is 15 or 85 : c.Percentile is 25 or 75)).OrderBy(c => c.Percentile);
    }

    /// <summary>
    /// The 25th and 75th percentiles, from the 15th, 50th and 85th. The WHO's figures are M(1+LSz)^(1/L), whose logarithm is all but a parabola in z
    /// this near the middle, so one through those three is right to within a gram or two: a test compares them at every age.
    /// </summary>
    public static (double Low, double High) Quarters(double below, double middle, double above)
    {
        const double Z = 0.674490 / 1.036433;
        var (down, up) = (Math.Log(below / middle), Math.Log(above / middle));
        var (slope, bend) = ((up - down) / 2, (up + down) / 2);
        return (middle * Math.Exp(bend * Z * Z - slope * Z), middle * Math.Exp(bend * Z * Z + slope * Z));
    }

    private static readonly IReadOnlyList<(GrowthMeasure, string, string)> Sizes = [(GrowthMeasure.Weight, "Weight", "kg"), (GrowthMeasure.Length, "Length", "cm"), (GrowthMeasure.Head, "Round the head", "cm")];

    private async Task<Chart> SolidsAsync(ChartAt at, CancellationToken ct)
    {
        var weeks = new Dictionary<DateOnly, SolidsWeek>();
        // Weeks are whole, so one that two askings share comes twice, the same.
        foreach (var (start, end) in Askings(at.First, at.Last)) foreach (var w in (await api.ChartSolidsAsync(start, end, ct)).Weeks) weeks[Day(w.Date)] = w;
        if (weeks.Count == 0) return Chart.Nothing("No solid food recorded in this time.");
        var first = Week(at.First);
        var all = Enumerable.Range(0, (at.Last.DayNumber - first.DayNumber) / 7 + 1).Select(n => first.AddDays(7 * n)).ToList();
        // The weeks count different foods. How often allergens were given is in what was eaten, meals and all.
        var allergens = weeks.Values.Any(w => w.Allergens > 0) ? (await api.FoodsAsync(home.Zone.Id, ct, deleted: true)).Where(f => f.Allergen).Select(f => f.Id).ToHashSet() : [];
        var given = new Dictionary<DateOnly, int>();
        if (allergens.Count > 0)
        {
            foreach (var (start, end) in Askings(first, all[^1].AddDays(6), 91))
                foreach (var s in await api.ServingsAsync(start, end, ct, withMilk: true))
                    given[Week(Day(s.Date))] = given.GetValueOrDefault(Week(Day(s.Date))) + s.Foods.Count(f => allergens.Contains(f.FoodId));
        }

        static string Times(int n) => Words.Count(n, "time", "times");
        IReadOnlyList<(double, string)> bottom = [.. new[] { 0, all.Count / 2, all.Count - 1 }.Distinct().Select(n => ((n + 0.5) / all.Count, Short(all[n])))];
        return new($"{Words.Count(weeks.Values.Max(w => w.Foods), "food", "foods")} in the fullest week", $"Different foods in each week, from {CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(starts.Home)}. Allergens are egg, nuts, milk and the other common ones.",
            [
                new Plot("Different foods", "foods", ["Allergens", "Other foods"])
                {
                    Colours = ["allergens", "foods"], Bottom = bottom, Whole = true,
                    Slots = [.. all.Select(w => weeks.TryGetValue(w, out var had) && had.Foods > 0 ? new PlotSlot($"Week of {Short(w)}: {Words.Count(had.Foods, "food", "foods")}, {Words.Count(had.Allergens, "allergen", "allergens")}", [at.Shows("allergens") ? had.Allergens : 0, at.Shows("foods") ? had.Foods - had.Allergens : 0]) : new PlotSlot($"Week of {Short(w)}: nothing recorded", null))],
                }.Scaled(),
                .. at.Shows("given") ? [new Plot("Allergens, each time given", "times", ["Allergens given"]) { Colours = ["allergens"], Slots = [.. all.Select(w => given.GetValueOrDefault(w) is > 0 and var n ? new PlotSlot($"Week of {Short(w)}: an allergen {Times(n)}", [n]) : new PlotSlot($"Week of {Short(w)}: no allergens", null))], Bottom = bottom, Whole = true }.Scaled(least: 2)] : (Plot[])[],
                .. at.Shows("reactions") ? [new Plot("Reactions", "reactions", ["Reactions"]) { Colours = ["reaction"], Slots = [.. all.Select(w => weeks.TryGetValue(w, out var had) && had.Reactions > 0 ? new PlotSlot($"Week of {Short(w)}: {Words.Count(had.Reactions, "reaction", "reactions")}", [had.Reactions]) : new PlotSlot($"Week of {Short(w)}: no reactions", null))], Bottom = bottom, Whole = true }.Scaled(least: 2)] : (Plot[])[],
            ], ["Week from", "Foods", "Allergens", "Allergens given, times", "Reactions"], [.. weeks.OrderByDescending(w => w.Key).Select(w => (IReadOnlyList<string>)[Date(w.Key) + (w.Key == Week(home.Today) ? ", so far" : ""), $"{w.Value.Foods}", $"{w.Value.Allergens}", $"{given.GetValueOrDefault(w.Key)}", $"{w.Value.Reactions}"])])
        {
            Parts = [Bar("allergens", "Allergens"), Bar("foods", "Other foods"), Bar("given", "Each time given", "allergens"), Bar("reactions", "Reactions", "reaction")],
            Sums = [.. at.Last == home.Today ? [("This week", Words.Count(weeks.GetValueOrDefault(all[^1])?.Foods ?? 0, "food", "foods"))] : ((string, string)[])[], ("Allergens given", Times(given.Values.Sum())), ("Reactions", $"{weeks.Values.Sum(w => w.Reactions)}")],
        };
    }

    /// <summary>The first day of its week, as the home's weeks start.</summary>
    private DateOnly Week(DateOnly day) => IWeeks.StartOf(day, starts.Home);

    private async Task<Chart> NurseryAsync(ChartAt at, CancellationToken ct)
    {
        // The last 24 hours go back into yesterday. A day before today is from its midnight.
        var lately = at.Lately(home.Today);
        var room = await RoomAsync(at, lately ? at.First.AddDays(-1) : at.First, ct);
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

        return new($"{last!.TemperatureC:0.0} °C", $"{room.Sensor}, {Moment(last.Time)}. Each point is the average of {(room.MinutesEach == DayLong ? "a day" : room.MinutesEach < 60 ? $"{room.MinutesEach} minutes" : Words.Count(room.MinutesEach / 60, "hour", "hours"))}.",
            [new Plot("Nursery", "°C", ["Nursery"]) { Colours = ["room"], Measured = [.. lines.Select(l => new PlotLine(l))], Bottom = Along(at, from, to) }.Scaled(fromNought: false)],
            ["When", "°C", "Lowest", "Highest", "Readings"], [.. Enumerable.Reverse(temperatures).Select(t => (IReadOnlyList<string>)[Moment(t.Time), $"{t.TemperatureC:0.0}", $"{t.LowestC:0.0}", $"{t.HighestC:0.0}", $"{t.Readings}"])])
        {
            // Of what was read, not of the averages: three hours' average hides a cold hour.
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

    // The API gives a year at a time, so longer is asked for in parts, each long enough that the parts are alike.

    private static IEnumerable<(DateOnly First, DateOnly Last)> Askings(DateOnly first, DateOnly last, int most = 366)
    {
        var days = last.DayNumber - first.DayNumber + 1;
        var parts = (days + most - 1) / most;
        return Enumerable.Range(0, parts).Select(n => (first.AddDays(days * n / parts), first.AddDays(days * (n + 1) / parts - 1)));
    }

    /// <summary>The first day with anything the chart is of, looking back a year at a time: to the birth, and on for as long as there's any. Today, when there's none.</summary>
    private async Task<DateOnly> FirstAsync(ChartAt at, CancellationToken ct)
    {
        DateOnly? born = (await api.GetAsync<Baby>("baby", 0, ct)).BirthDate is { Length: > 0 } date ? Day(date) : null;
        var (found, last) = (at.Last, at.Last);
        while (last.DayNumber > at.Last.DayNumber - at.Most)
        {
            var first = last.AddDays(-365);
            var its = await WithAnyAsync(at.Name, first, last, ct);
            if (its.Count > 0) found = its.Min();
            else if (born is null || first <= born) break;
            last = first.AddDays(-1);
        }

        return found.DayNumber > at.Last.DayNumber - at.Most ? found : at.Last.AddDays(1 - at.Most);
    }

    private async Task<List<DateOnly>> WithAnyAsync(string name, DateOnly first, DateOnly last, CancellationToken ct) => name switch
    {
        "medicines" => [.. (await api.ChartDosesAsync(first, last, home.Zone.Id, ct)).Medicines.SelectMany(m => m.Days).Select(d => Day(d.Date))],
        "solids" => [.. (await api.ChartSolidsAsync(first, last, ct)).Weeks.Select(w => Day(w.Date))],
        "nursery" => [.. (await api.ChartRoomAsync(first, last, home.Zone.Id, ct)).Temperatures.Select(t => DateOnly.FromDateTime(home.Local(t.Time)))],
        "temperature" => [.. (await AllAsync<ListMeasurementsResponse, Measurement>("measurements", LocalTimes.StartOf(first, home.Zone), LocalTimes.StartOf(last.AddDays(1), home.Zone), l => l.Measurements, ct)).Where(m => m.HasTemperatureC).Select(m => DateOnly.FromDateTime(home.Local(m.Time)))],
        _ => [.. (await api.ChartDaysAsync(first, last, home.Zone.Id, ct)).Days.Where(d => name switch { "sleep" => d.Sleeps + d.OverlongSleeps, "breastfeeding" => d.TimedBreastFeeds, "nappies" => d.Wet + d.Dirty, _ => d.Feeds } > 0).Select(d => Day(d.Date))],
    };

    private async Task<ListDaysResponse> EveryDayAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var parts = new List<ListDaysResponse>();
        foreach (var (start, end) in Askings(first, last)) parts.Add(await api.ChartDaysAsync(start, end, home.Zone.Id, ct));
        if (parts.Count == 1) return parts[0];
        // Each part's usual day counts for as many days as it's of. Today isn't one of them.
        var slept = parts.Select(p => (p.AsleepByHour, Days: p.Days.Count(d => d.Sleeps > 0 && Day(d.Date) != home.Today))).Where(p => p.Days > 0 && p.AsleepByHour.Count > 0).ToList();
        return new() { Days = { parts.SelectMany(p => p.Days) }, AsleepByHour = { slept.Count == 0 ? parts[^1].AsleepByHour : Enumerable.Range(0, 24).Select(hour => slept.Sum(p => p.AsleepByHour[hour] * p.Days) / slept.Sum(p => p.Days)) } };
    }

    private async Task<List<MedicineDoses>> DosesAsync(ChartAt at, CancellationToken ct)
    {
        var all = new Dictionary<int, MedicineDoses>();
        foreach (var (start, end) in Askings(at.First, at.Last))
            foreach (var m in (await api.ChartDosesAsync(start, end, home.Zone.Id, ct)).Medicines)
                if (!all.TryAdd(m.MedicineId, m)) all[m.MedicineId].Days.Add(m.Days);
        return [.. all.Values.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.MedicineId)];
    }

    private const int DayLong = 24 * 60;

    private async Task<ListRoomTemperaturesResponse> RoomAsync(ChartAt at, DateOnly first, CancellationToken ct)
    {
        var parts = new List<ListRoomTemperaturesResponse>();
        foreach (var (start, end) in Askings(first, at.Last)) parts.Add(await api.ChartRoomAsync(start, end, home.Zone.Id, ct));
        if (!at.Monthly) return parts[0];
        // Eight points a day for years are more than can be seen, so one each.
        return new()
        {
            Sensor = parts.LastOrDefault(p => p.Temperatures.Count > 0)?.Sensor ?? parts[^1].Sensor, MinutesEach = DayLong,
            Temperatures =
            {
                parts.SelectMany(p => p.Temperatures).GroupBy(t => DateOnly.FromDateTime(home.Local(t.Time))).Select(day => new RoomTemperature
                {
                    Time = day.First().Time, Readings = day.Sum(t => t.Readings), TemperatureC = Math.Round(day.Sum(t => t.TemperatureC * t.Readings) / day.Sum(t => t.Readings), 1), LowestC = day.Min(t => t.LowestC), HighestC = day.Max(t => t.HighestC),
                }),
            },
        };
    }

    /// <summary>The days asked for, and with the six before, which the average of the last seven needs.</summary>
    private async Task<(Dictionary<DateOnly, ChartDay> Days, Dictionary<DateOnly, ChartDay> Wide)> DaysAsync(ChartAt at, Func<ChartDay, bool> counts, CancellationToken ct)
    {
        var wide = ByDate((await EveryDayAsync(Wide(at), at.Last, ct)).Days.Where(counts));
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

    /// <summary>With every one of its parts turned off there's nothing to average, which isn't nought.</summary>
    private List<PlotLine> Running(ChartAt at, Dictionary<DateOnly, ChartDay> wide, Func<ChartDay, double> figure, params string[] parts)
    {
        if (at.Weekly || !at.Shows(Running7) || parts.Length > 0 && !parts.Any(at.Shows)) return [];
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

    /// <summary>How many days a bar is: one, or of many a week, which is then the average of its days, or of very many a month, said as nought.</summary>
    private static int Span(ChartAt at) => at.Monthly ? 0 : at.Weekly ? 7 : 1;

    /// <summary>The first day of each bar.</summary>
    private static List<DateOnly> Starts(ChartAt at, int span) => span > 0
        ? [.. Enumerable.Range(0, (at.Days + span - 1) / span).Select(n => at.First.AddDays(n * span))]
        : [at.First, .. Enumerable.Range(1, (at.Last.Year - at.First.Year) * 12 + at.Last.Month - at.First.Month).Select(n => at.First.AddDays(1 - at.First.Day).AddMonths(n))];

    private List<(DateOnly First, DateOnly Last, string Name)> Buckets(ChartAt at, int? days = null)
    {
        var span = days ?? Span(at);
        var starts = Starts(at, span);
        return [.. starts.Select((d, n) => (d, n + 1 < starts.Count ? starts[n + 1].AddDays(-1) : at.Last, span == 0 ? d.ToString("MMMM yyyy", CultureInfo.InvariantCulture) : span == 7 ? $"Week of {Short(d)}" : d == home.Today ? "Today so far" : d.ToString("ddd d MMM", CultureInfo.InvariantCulture)))];
    }

    /// <summary>What's turned off is drawn as nothing, and still said. A figure with no part is only said.</summary>
    private List<PlotSlot> Slots(ChartAt at, Dictionary<DateOnly, ChartDay> days, IReadOnlyList<(string? Part, Func<ChartDay, double> Of)> figures, Func<IReadOnlyList<double>, string> say) =>
    [
        .. Buckets(at).Select(b =>
        {
            var its = days.Where(d => d.Key >= b.First && d.Key <= b.Last && (!at.Weekly || d.Key < home.Today)).Select(d => d.Value).ToList();
            // Today isn't in a week's average, but it's said when it's all the week has.
            var soFar = its.Count == 0 && at.Weekly && b.First <= home.Today && b.Last >= home.Today && days.ContainsKey(home.Today);
            if (soFar) its = [days[home.Today]];
            if (its.Count == 0) return new PlotSlot($"{b.Name}: nothing recorded", null);
            var values = figures.Select(f => its.Average(f.Of)).ToList();
            return new PlotSlot($"{b.Name}{(soFar ? ", only today so far" : "")}: {say(values)}{(at.Weekly && !soFar ? " a day" : "")}", [.. figures.Zip(values).Where(f => f.First.Part is not null).Select(f => at.Shows(f.First.Part!) ? f.Second : 0)]);
        }),
    ];

    /// <summary>A few dates along the bottom. Bars are named at their middle, and points at the start of the day.</summary>
    private static List<(double, string)> Dates(ChartAt at, bool points = false, int? span = null)
    {
        var starts = Starts(at, span ?? Span(at));
        var each = starts.Count <= 7 && at.Days <= 31 ? 1 : (int)Math.Ceiling(starts.Count / 4.3);
        return [.. starts.Select((d, n) => (d, n)).Where(s => s.n % each == 0).Select(s => (points ? (double)(s.d.DayNumber - at.First.DayNumber) / at.Days : (s.n + 0.5) / starts.Count, s.d.ToString(at.Days <= 7 ? "ddd" : at.Days > 366 || (span ?? Span(at)) == 0 ? "MMM yy" : "d MMM", CultureInfo.InvariantCulture)))];
    }

    private List<IReadOnlyList<string>> Rows(Dictionary<DateOnly, ChartDay> days, Func<DateOnly, ChartDay, string[]> cells) => [.. days.OrderByDescending(d => d.Key).Select(d => (IReadOnlyList<string>)[Dated(d.Key), .. cells(d.Key, d.Value)])];

    /// <summary>A day's name in the table and the file of figures. Today isn't over, and its figures aren't a whole day's.</summary>
    private string Dated(DateOnly day) => Date(day) + (day == home.Today ? ", so far" : "");

    private (DateTime From, DateTime To) Instants(ChartAt at) => (LocalTimes.StartOf(at.First, home.Zone), LocalTimes.StartOf(at.Last.AddDays(1), home.Zone));
    private static DateOnly Day(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Date(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string Short(DateOnly day) => day.ToString("d MMM", CultureInfo.InvariantCulture);
    private static string Short(DateTime at) => Short(DateOnly.FromDateTime(at));
    private string Moment(Google.Protobuf.WellKnownTypes.Timestamp at) => home.Local(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    private static string Span(double minutes) => Household.Span((int)Math.Round(minutes));
    private static string Ordinal(int n) => n + (n % 100 is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
}
