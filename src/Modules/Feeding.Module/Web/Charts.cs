using System.Globalization;
using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>One of a plot's marks across its width: a day, a week or an hour. No values is a gap.</summary>
public sealed record PlotSlot(string Say, IReadOnlyList<double>? Values);

/// <summary>A dot, or a corner of a line: how far across and up, 0 to 1 and in the plot's own unit.</summary>
public sealed record PlotPoint(double Across, double Figure, string Say = "")
{
    /// <summary>Which of the plot's kinds it is, from 1: its colour, and its shape.</summary>
    public int Kind { get; init; } = 1;
    /// <summary>How many others are at the same place already: it's drawn a little to the side of them.</summary>
    public int Beside { get; init; }
}

/// <summary>An hour of a day in a grid. <paramref name="Share"/> is how strongly it's coloured, 0 to 1.</summary>
public sealed record PlotCell(int Hour, int Row, double Share, string Say);

/// <summary>Something in a chart that can be turned off, and so its key too.</summary>
/// <param name="Look">"block", "dot1" to "dot3", "line", "dashes" or "band".</param>
public sealed record ChartPart(string Id, string Name, string Look, string Colour = "");

/// <param name="Strong">Drawn heavier, as the one in the middle.</param>
public sealed record PlotLine(IReadOnlyList<PlotPoint> Points, string Name = "", bool Strong = false);

/// <summary>One plot. It has slots, stacked in the order of its key, or lines and dots.</summary>
public sealed record Plot(string Name, string Unit, IReadOnlyList<string> Key)
{
    public IReadOnlyList<PlotSlot> Slots { get; init; } = [];
    public IReadOnlyList<PlotLine> Lines { get; init; } = [];
    /// <summary>What has been measured: a line and its dots.</summary>
    public IReadOnlyList<PlotLine> Measured { get; init; } = [];
    public IReadOnlyList<PlotPoint> Dots { get; init; } = [];
    /// <summary>Where along the bottom each word goes, 0 to 1.</summary>
    public IReadOnlyList<(double Across, string Words)> Bottom { get; init; } = [];
    /// <summary>Figures to compare with, and what each is.</summary>
    public IReadOnlyList<(double Figure, string Words)> Limits { get; init; } = [];
    /// <summary>Each kind's own colour, by its name in feeding.css, in the order of the key.</summary>
    public IReadOnlyList<string> Colours { get; init; } = ["feed"];
    /// <summary>Bars beside each other in a slot, not on top of each other.</summary>
    public bool Side { get; init; }
    /// <summary>What's usual, behind everything else.</summary>
    public (double From, double To)? Band { get; init; }
    public IReadOnlyList<PlotCell> Cells { get; init; } = [];
    /// <summary>For a plot with a row for each day: how many, from the bottom, and the words beside some of them.</summary>
    public int Rows { get; init; }
    public IReadOnlyList<(double Up, string Words)> Beside { get; init; } = [];
    /// <summary>Where the axis starts. Only bars have to start at nought.</summary>
    public double From { get; init; }
    public double To { get; init; } = 1;
    public double Step { get; init; } = 1;

    public string Up(double figure) => Math.Clamp((figure - From) / (To - From) * 100, 0, 100).ToString("0.##", CultureInfo.InvariantCulture);
    /// <summary>How far down from the top.</summary>
    public string Down(double figure) => (100 - Math.Clamp((figure - From) / (To - From) * 100, 0, 100)).ToString("0.##", CultureInfo.InvariantCulture);
    public static string Percent(double across) => (across * 100).ToString("0.##", CultureInfo.InvariantCulture);
    public IEnumerable<double> Ticks => Enumerable.Range(0, (int)Math.Round((To - From) / Step) + 1).Select(n => Math.Round(From + n * Step, 6));

    /// <summary>With an axis of round figures that takes everything in.</summary>
    public Plot Scaled(bool fromNought = true, double least = 0, double lowest = double.MaxValue)
    {
        var all = Slots.Where(s => s.Values is not null).Select(s => Side ? s.Values!.Max() : s.Values!.Sum()).Concat(Lines.Concat(Measured).SelectMany(l => l.Points).Concat(Dots).Select(p => p.Figure)).ToList();
        all.AddRange(Limits.Select(l => l.Figure));
        if (Band is { } band) all.AddRange([band.From, band.To]);
        var (low, high) = (fromNought ? 0 : Math.Min(all.DefaultIfEmpty(0).Min(), lowest), Math.Max(all.DefaultIfEmpty(0).Max(), least));
        if (high <= low) high = low + 1;
        var rough = (high - low) / 4;
        var ten = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = new[] { 1, 2, 5, 10 }.Select(n => n * ten).First(n => n >= rough * 0.999);
        // Counts have no halves.
        if (Whole) step = Math.Max(1, step);
        var (from, to) = (Math.Floor(low / step + 1e-9) * step, Math.Ceiling(high / step - 1e-9) * step);
        // A limit's words stand on its line, so there's room for them above it.
        if (Limits.Any(l => l.Figure > to - 0.1 * (to - from))) to += step;
        return this with { From = from, To = to, Step = step };
    }

    public bool Whole { get; init; }
}

/// <summary>A chart's page.</summary>
/// <param name="Headline">The one figure to take away.</param>
public sealed record Chart(string Headline, string About, IReadOnlyList<Plot> Plots, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    /// <summary>The range it was drawn over, where that depends on what there was.</summary>
    public string? Range { get; init; }
    /// <summary>The first day of all time, where that's what was asked for.</summary>
    public DateOnly? Since { get; init; }
    /// <summary>What can be turned on and off.</summary>
    public IReadOnlyList<ChartPart> Parts { get; init; } = [];
    /// <summary>A few figures in a row.</summary>
    public IReadOnlyList<(string Name, string Figure)> Sums { get; init; } = [];

    public static Chart Nothing(string about) => new("", about, [], [], []);
}

/// <summary>Which chart, over what time, seen how: kept in the page's address.</summary>
/// <param name="From">The first day, where someone chose both.</param>
/// <param name="Off">What's been turned off.</param>
public sealed partial record ChartAt(string Name, string Range, string View, DateOnly Last, DateOnly? From, IReadOnlyList<string> Off)
{
    public const string Own = "own";
    public const string Ever = "all";
    private const string Iso = "yyyy-MM-dd";

    public static readonly IReadOnlyList<(string Name, string Title, string About)> All =
    [
        ("intake", "Milk by bottle", "Expressed milk, formula and other milk, in mL"), ("feeds", "Feeds", "How many, how far apart, and when"), ("breastfeeding", "Breastfeeding", "Minutes at the breast"),
        ("sleep", "Sleep", "Night and day, the longest, and by hour"), ("nappies", "Nappies", "Wet and dirty"), ("medicines", "Medicines", "Doses beside what's allowed"),
        ("temperature", "Temperature", "The baby's own"), ("growth", "Growth", "Weight, length and head, beside the WHO's standards"), ("solids", "Solids", "Foods, allergens and reactions by week"),
        ("nursery", "Nursery", "How warm the room is"),
    ];

    /// <summary>Whose, when there are several: another tab may be about another child.</summary>
    public int? Baby { get; init; }

    /// <summary>The kind it's about, for its colour and its icon.</summary>
    public static (string Kind, string Icon) MarkOf(string name) => name switch
    {
        "sleep" => ("sleep", "moon"), "nappies" => ("nappy", "nappy"), "medicines" => ("dose", "pill"), "growth" => ("measurement", "scale"), "temperature" => ("measurement", "thermometer"), "solids" => ("solids", "mise"), "nursery" => ("room", "home"), _ => ("feed", "feeding"),
    };

    public string Title => All.First(c => c.Name == Name).Title;
    public bool ByAge => Name == "growth";
    /// <summary>The first day with anything, for all time. It isn't in the address, as only the records say.</summary>
    public DateOnly? Since { get; init; }
    public int Days => (From ?? (Range == Ever ? Since ?? Last : null)) is { } from ? Last.DayNumber - from.DayNumber + 1 : Range switch { "1" => 1, "30" => 30, "90" => 90, "year" => 364, _ => 7 };
    public DateOnly First => Last.AddDays(1 - Days);
    /// <summary>A bar for each week, or month: a day each would be too thin.</summary>
    public bool Weekly => Days > 120;
    public bool Monthly => Days > 400;
    /// <summary>Whether every feed or hour is drawn by itself. A year of those is too many to tell apart.</summary>
    public bool Each => (Name, View) is ("intake" or "breastfeeding", "each") or ("feeds", "gaps" or "clock") or ("sleep", "grid");
    /// <summary>The most days at once: six years, or what can still be told apart.</summary>
    public int Most => Each ? 90 : 6 * 366;
    /// <summary>The last 24 hours, which go back into yesterday. A day someone chose is that day.</summary>
    public bool Lately(DateOnly today) => Range == "1" && Last == today;
    public bool Shows(string part) => !Off.Contains(part);

    public IReadOnlyList<(string Id, string Name)> Ranges => Name switch
    {
        "growth" => [("6", "6 months"), ("12", "12 months"), ("24", "2 years"), (Ever, "All")],
        "nursery" => [("1", "24h"), ("7", "7d"), ("30", "30d"), ("90", "90d"), ("year", "1y"), (Ever, "All")],
        _ when Each => [("7", "7d"), ("30", "30d"), ("90", "90d")],
        _ => [("7", "7d"), ("30", "30d"), ("90", "90d"), ("year", "1y"), (Ever, "All")],
    };

    /// <summary>What it opens on, as it always has.</summary>
    private string Usual => Name is "breastfeeding" or "solids" ? "30" : Ranges[0].Id;

    public IReadOnlyList<(string Id, string Name)> Views => Name switch
    {
        "intake" => [("total", "By day"), ("side", "Side by side"), ("each", "Each bottle")],
        "feeds" => [("count", "Count"), ("clock", "Clock"), ("gap", "Usual gap"), ("gaps", "Each gap")],
        "breastfeeding" => [("total", "By day"), ("count", "Count"), ("each", "Each feed")],
        "sleep" => [("total", "Total"), ("longest", "Longest stretch"), ("hours", "24h distribution"), ("grid", "Each day")],
        "medicines" => [("all", "Together"), ("each", "One each")],
        // Which lines are beside the middle one: worked out here, or the WHO's own.
        "growth" => [("quarters", "25th, 75th"), ("outer", "15th, 85th")], _ => [],
    };

    /// <summary>What's asked for, or the usual in place of anything that isn't one of its choices. <paramref name="opens"/> is the days whoever is asking has chosen. What's usual for growth is up to the baby's age, so its range is then empty until the chart is made.</summary>
    public static ChartAt? Of(string name, string? range, string? view, string? to, DateOnly today, string? from = null, IEnumerable<string>? off = null, string? opens = null)
    {
        if (All.All(c => c.Name != name)) return null;
        var last = Date(to) is { } end && end < today ? end : today;
        var at = new ChartAt(name, "", "", last, null, [.. (off ?? []).Where(o => PartId.IsMatch(o)).Distinct().Take(30)]);
        at = at with { View = at.Views.Any(v => v.Id == view) ? view! : at.Views.Select(v => v.Id).FirstOrDefault() ?? "" };
        if (range == Own && !at.ByAge && Date(from) is { } first)
        {
            if (first > last) (first, last) = (last, first < today ? first : today);
            return at with { Range = Own, Last = last, From = last.DayNumber - first.DayNumber < at.Most ? first : last.AddDays(1 - at.Most) };
        }

        at = at with { Range = at.Ranges.Any(r => r.Id == range) ? range! : at.ByAge ? "" : at.Each && range is "year" or Ever ? "90" : at.Ranges.Any(r => r.Id == opens) ? opens! : at.Usual };
        return at.Range == Ever ? at with { Last = today } : at;
    }

    private static DateOnly? Date(string? sent) => DateOnly.TryParseExact(sent, Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2001 and < 9998 ? day : null;

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9]{1,16}\\z")]
    private static partial System.Text.RegularExpressions.Regex PartId { get; }

    /// <summary>As many days on, or back.</summary>
    public ChartAt Moved(int by, DateOnly today)
    {
        var last = Last.AddDays(by * Days) is var to && to < today ? to : today;
        return this with { Last = last, From = From is null ? null : last.AddDays(1 - Days) };
    }

    /// <summary>With one of its parts turned off, or on again.</summary>
    public ChartAt Turned(string part) => this with { Off = Shows(part) ? [.. Off, part] : [.. Off.Where(o => o != part)] };

    /// <summary>Today is said by saying nothing, so that it's still today tomorrow, unless the days were chosen.</summary>
    public string Url(DateOnly today) => $"/feeding/charts/{Name}?range={Range}{(View.Length > 0 ? $"&view={View}" : "")}{(From is { } from ? $"&from={from.ToString(Iso, CultureInfo.InvariantCulture)}" : "")}"
        + (From is not null || Last < today ? $"&to={Last.ToString(Iso, CultureInfo.InvariantCulture)}" : "") + string.Concat(Off.Select(o => $"&off={o}")) + (Baby is { } baby ? $"&{CurrentBaby.Field}={baby}" : "");
}
