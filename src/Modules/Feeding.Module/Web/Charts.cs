using System.Globalization;
using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>One of a plot's marks across its width: a day, a week or an hour. No values is a gap.</summary>
public sealed record PlotSlot(string Say, IReadOnlyList<double>? Values);

/// <summary>A dot, or a corner of a line: how far across and up, 0 to 1 and in the plot's own unit.</summary>
public sealed record PlotPoint(double Across, double Figure, string Say = "");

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
    /// <summary>A figure to compare with, and what it is.</summary>
    public (double Figure, string Words)? Limit { get; init; }
    /// <summary>Which of the host's chart colours the first in the key has.</summary>
    public int Colour { get; init; } = 1;
    /// <summary>Where the axis starts. Only bars have to start at nought.</summary>
    public double From { get; init; }
    public double To { get; init; } = 1;
    public double Step { get; init; } = 1;

    public string Up(double figure) => Math.Clamp((figure - From) / (To - From) * 100, 0, 100).ToString("0.##", CultureInfo.InvariantCulture);
    public static string Percent(double across) => (across * 100).ToString("0.##", CultureInfo.InvariantCulture);
    public IEnumerable<double> Ticks => Enumerable.Range(0, (int)Math.Round((To - From) / Step) + 1).Select(n => Math.Round(From + n * Step, 6));

    /// <summary>With an axis of round figures that takes everything in.</summary>
    public Plot Scaled(bool fromNought = true, double least = 0)
    {
        var all = Slots.Where(s => s.Values is not null).Select(s => s.Values!.Sum()).Concat(Lines.Concat(Measured).SelectMany(l => l.Points).Concat(Dots).Select(p => p.Figure)).ToList();
        if (Limit is { } limit) all.Add(limit.Figure);
        var (low, high) = (fromNought ? 0 : all.DefaultIfEmpty(0).Min(), Math.Max(all.DefaultIfEmpty(0).Max(), least));
        if (high <= low) high = low + 1;
        var rough = (high - low) / 4;
        var ten = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = new[] { 1, 2, 5, 10 }.Select(n => n * ten).First(n => n >= rough * 0.999);
        // Counts have no halves.
        if (Whole) step = Math.Max(1, step);
        return this with { From = Math.Floor(low / step + 1e-9) * step, To = Math.Ceiling(high / step - 1e-9) * step, Step = step };
    }

    public bool Whole { get; init; }
}

/// <summary>A chart's page.</summary>
/// <param name="Headline">The one figure to take away.</param>
public sealed record Chart(string Headline, string About, IReadOnlyList<Plot> Plots, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    /// <summary>The range it was drawn over, where that depends on what there was.</summary>
    public string? Range { get; init; }

    public static Chart Nothing(string about) => new("", about, [], [], []);
}

/// <summary>Which chart, over what time, seen how: kept in the page's address.</summary>
public sealed record ChartAt(string Name, string Range, string View, DateOnly Last)
{
    public static readonly IReadOnlyList<(string Name, string Title, string About)> All =
    [
        ("intake", "Milk by bottle", "Expressed milk and formula, in mL"), ("feeds", "Feeds", "How many, and how far apart"), ("breastfeeding", "Breastfeeding", "Minutes at the breast"),
        ("sleep", "Sleep", "Night and day, the longest, and by hour"), ("nappies", "Nappies", "Wet and dirty"), ("medicines", "Medicines", "Doses beside what's allowed"),
        ("temperature", "Temperature", "The baby's own"), ("growth", "Growth", "Weight, length and head, beside the WHO's standards"), ("solids", "Solids", "Foods, allergens and reactions by week"),
        ("nursery", "Nursery", "How warm the room is"),
    ];

    /// <summary>Whose, when there are several: another tab may be about another child.</summary>
    public int? Baby { get; init; }
    public string Title => All.First(c => c.Name == Name).Title;
    public bool ByAge => Name == "growth";
    public int Days => Range switch { "30" => 30, "90" => 90, "year" => 364, _ => 7 };
    public DateOnly First => Last.AddDays(1 - Days);

    public IReadOnlyList<(string Id, string Name)> Ranges => ByAge ? [("6", "6 months"), ("12", "12 months"), ("24", "2 years")]
        : Name == "solids" ? [("30", "30 days"), ("90", "90 days"), ("year", "Year")] : [("7", "Week"), ("30", "30 days"), ("90", "90 days"), ("year", "Year")];

    public IReadOnlyList<(string Id, string Name)> Views => Name switch
    {
        "feeds" => [("count", "How many"), ("gap", "How far apart")], "breastfeeding" => [("total", "By day"), ("each", "Each feed")],
        "sleep" => [("total", "Total"), ("longest", "Longest"), ("hours", "By hour")], _ => [],
    };

    /// <summary>What's asked for, or the usual in place of anything that isn't one of its choices. What's usual for growth is up to the baby's age, so its range is then empty until the chart is made.</summary>
    public static ChartAt? Of(string name, string? range, string? view, string? to, DateOnly today)
    {
        if (All.All(c => c.Name != name)) return null;
        var at = new ChartAt(name, "", "", DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) && last < today && last.Year >= 2001 ? last : today);
        return at with
        {
            Range = at.Ranges.Any(r => r.Id == range) ? range! : at.ByAge ? "" : at.Ranges[0].Id,
            View = at.Views.Any(v => v.Id == view) ? view! : at.Views.Select(v => v.Id).FirstOrDefault() ?? "",
        };
    }

    public string Url(DateOnly today) => $"/feeding/charts/{Name}?range={Range}{(View.Length > 0 ? $"&view={View}" : "")}{(Last < today ? $"&to={Last:yyyy-MM-dd}" : "")}{(Baby is { } baby ? $"&{CurrentBaby.Field}={baby}" : "")}";
}
