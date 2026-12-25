using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Forecasts;

namespace Prospera.Server.Web;

/// <summary>Which forecast a page shows, and the addresses of it and of the events behind its figures.</summary>
/// <param name="Years">0 for as many as the assumptions say.</param>
/// <param name="PersonId">Whose share; empty for the household.</param>
public sealed record ForecastAsk(int Years, string PersonId)
{
    public static readonly IReadOnlyList<int> Periods = [1, 5, 10, 30];

    /// <summary>The what-if it is with; empty for today's plan.</summary>
    public string ScenarioId { get; init; } = "";

    /// <summary>From an address, where anything unknown is left out.</summary>
    public static ForecastAsk Of(string? years, string? who, HouseholdNames names) =>
        new(int.TryParse(years, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && Periods.Contains(number) ? number : 0, names.People.Any(p => p.Id == who) ? who! : "");

    public string Page => ScenarioId.Length > 0 ? ScenarioForms.Url(ScenarioId, Years) : "/forecast" + Query();

    /// <summary>The events a figure adds up. Without any narrowing, all of them.</summary>
    /// <param name="tax">Whose refunds and tax bills; empty for every event.</param>
    public string Events(string account = "", ForecastFigure figure = default, ForecastEventKind kind = default, DateOnly? from = null, DateOnly? to = null, string page = "", string tax = "") =>
        "/forecast/events" + Query(("account", account), ("figure", figure == default ? "" : figure.ToString()), ("kind", kind == default ? "" : kind.ToString()),
            ("from", from is { } first ? DayText.ForInput(first) : ""), ("to", to is { } last ? DayText.ForInput(last) : ""), ("tax", tax), ("page", page));

    private string Query(params IEnumerable<(string Name, string Value)> more)
    {
        var given = new[] { ("years", Years == 0 ? "" : $"{Years}"), ("who", PersonId), ("whatif", ScenarioId) }.Concat(more).Where(p => p.Item2.Length > 0).Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}").ToList();
        return given.Count == 0 ? "" : "?" + string.Join('&', given);
    }
}

/// <summary>A run as the pages draw it: every month for up to five years, then fewer dates, so that a table stays readable.</summary>
public sealed class ForecastShown
{
    private readonly RunForecastResponse run;
    private readonly List<int> at;

    public ForecastShown(RunForecastResponse run)
    {
        this.run = run;
        Step = run.Points.Count switch { > 200 => 12, > 70 => 3, _ => 1 };
        // Counted back from the end, which is always shown, as today is.
        at = [.. Enumerable.Range(0, run.Points.Count).Where(i => i == 0 || (run.Points.Count - 1 - i) % Step == 0)];
        Dates = [.. at.Select(i => run.Points[i].Date.ToDay())];
    }

    /// <summary>Months between the dates shown.</summary>
    public int Step { get; }

    /// <summary>Today first, then the ends of months.</summary>
    public IReadOnlyList<DateOnly> Dates { get; }

    public ForecastPoint Point(int row) => run.Points[at[row]];

    /// <summary>What a flow comes to since the row before; 0 for today.</summary>
    public long Since(int row, Func<ForecastPoint, long> flow) => row == 0 ? 0 : run.Points.Take(at[row] + 1).Skip(at[row - 1] + 1).Sum(flow);

    public IReadOnlyList<(DateOnly Date, long Cents)> Line(Func<ForecastPoint, long> figure) => [.. at.Select(i => (run.Points[i].Date.ToDay(), figure(run.Points[i])))];

    /// <summary>What the everyday, offset and savings accounts hold together at a point.</summary>
    public static long Cash(RunForecastResponse run, ForecastPoint point) => Total(run, point, k => k.HoldsCash());

    public static long Total(RunForecastResponse run, ForecastPoint point, Func<AccountKind, bool> which) => run.Accounts.Zip(point.BalancesCents).Where(b => which(b.First.Kind)).Sum(b => b.Second);

    /// <summary>The days a row's events are from: those after the row before.</summary>
    public (DateOnly From, DateOnly To) Days(int row) => (row == 0 ? Dates[0] : row == 1 ? Dates[0] : Dates[row - 1].AddDays(1), Dates[row]);

    public string RowName(int row) => row == 0 ? "Today" : MonthName(Dates[row]);

    public static string MonthName(DateOnly day) => day.ToString("MMM yyyy", CultureInfo.InvariantCulture);
}
