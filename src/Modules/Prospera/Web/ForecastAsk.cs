using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Which forecast a page shows, and the addresses of it and of the events behind its figures.</summary>
/// <param name="Years">0 for as many as the assumptions say.</param>
/// <param name="PersonId">Whose share; empty for the household.</param>
public sealed record ForecastAsk(int Years, string PersonId)
{
    /// <summary>The what-if it is with; empty for today's plan.</summary>
    public string ScenarioId { get; init; } = "";

    /// <summary>Whether the household's graphs show each person, as the address or whoever looks says; null when neither does.</summary>
    public bool? EachPerson { get; init; }

    /// <summary>Which graph the page shows, a slug of <see cref="Views"/>; empty for the one it opens on.</summary>
    public string Show { get; init; } = "";

    /// <summary>The graph it opens on for whoever looks, which an address needn't say.</summary>
    public string OpensOn { get; init; } = "";

    /// <summary>The page's graphs, one at a time.</summary>
    public static readonly IReadOnlyList<(string Slug, string Name)> Views = [(ProsperaSettings.Cash, "Cash"), ("balances", "Balances"), ("worth", "Net worth"), ("debts", "Debts")];

    /// <summary>From an address, where anything unknown is left out.</summary>
    public static ForecastAsk Of(string? years, string? who, HouseholdNames names, HomeChoices home) =>
        new(YearsOf(years, home), names.People.Any(p => p.Id == who) ? who! : "");

    /// <summary>The years in an address, when they are offered; 0 for as many as the assumptions say.</summary>
    public static int YearsOf(string? years, HomeChoices home) => int.TryParse(years, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && Horizons.Offered(home).Contains(number) ? number : 0;

    /// <summary>The forecast page's, or its file's: the address decides, then what whoever looks chose, for themselves or on this screen.</summary>
    public static ForecastAsk Of(HttpRequest request, HouseholdNames names, ISettings settings, HomeChoices home) =>
        Of(request.Query["years"], request.Query["who"], names, home) with
        {
            EachPerson = request.Query["people"].ToString() switch { "1" => true, "0" => false, _ => settings.Get(ProsperaSettings.EachPerson, request.HttpContext) == ProsperaSettings.On ? true : null },
            Show = ShowOf(request, settings), OpensOn = settings.Get(ProsperaSettings.FirstGraph, request.HttpContext),
        };

    /// <summary>The graph a request's address asks for, otherwise the one the page opens on for whoever asks.</summary>
    public static string ShowOf(HttpRequest request, ISettings settings) => Views.Select(v => v.Slug).FirstOrDefault(slug => slug == request.Query["show"]) ?? settings.Get(ProsperaSettings.FirstGraph, request.HttpContext);

    /// <summary>Whether the graphs can show each person: for a household of two or three. More can't be told apart.</summary>
    public bool CanShowEach(HouseholdNames names) => PersonId.Length == 0 && names.People.Count is 2 or 3;

    public bool ShowsEach(HouseholdNames names) => EachPerson == true && CanShowEach(names);

    public RunForecastRequest ToRequest(HouseholdNames names) => new() { Years = Years, PersonId = PersonId, ByPerson = ShowsEach(names) };

    public string Page => ScenarioId.Length > 0 ? ScenarioForms.Url(ScenarioId, Years) : "/prospera/forecast" + Query(("show", Show == OpensOn ? "" : Show), ("people", EachPerson switch { true => "1", false => "0", _ => "" }));

    /// <summary>The events a figure adds up. Without any narrowing, all of them.</summary>
    /// <param name="tax">Whose refunds and tax bills; empty for every event.</param>
    public string Events(string account = "", ForecastFigure figure = default, ForecastEventKind kind = default, DateOnly? from = null, DateOnly? to = null, string page = "", string tax = "") =>
        "/prospera/forecast/events" + Query(("account", account), ("figure", figure == default ? "" : figure.ToString()), ("kind", kind == default ? "" : kind.ToString()),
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
    private readonly IReadOnlyList<ForecastPoint> points;
    private readonly List<int> at;

    public ForecastShown(RunForecastResponse run) : this(run.Points) { }

    public ForecastShown(IReadOnlyList<ForecastPoint> points)
    {
        this.points = points;
        Step = points.Count switch { > 200 => 12, > 70 => 3, _ => 1 };
        // Counted back from the end, which is always shown, as today is.
        at = [.. Enumerable.Range(0, points.Count).Where(i => i == 0 || (points.Count - 1 - i) % Step == 0)];
        Dates = [.. at.Select(i => points[i].Date.ToDay())];
    }

    /// <summary>Months between the dates shown.</summary>
    public int Step { get; }

    /// <summary>Today first, then the ends of months.</summary>
    public IReadOnlyList<DateOnly> Dates { get; }

    public ForecastPoint Point(int row) => points[at[row]];

    /// <summary>What a flow comes to since the row before; 0 for today.</summary>
    public long Since(int row, Func<ForecastPoint, long> flow) => row == 0 ? 0 : points.Take(at[row] + 1).Skip(at[row - 1] + 1).Sum(flow);

    public IReadOnlyList<(DateOnly Date, long Cents)> Line(Func<ForecastPoint, long> figure) => [.. at.Select(i => (points[i].Date.ToDay(), figure(points[i])))];

    /// <summary>What the everyday, offset and savings accounts hold together at a point.</summary>
    public static long Cash(RunForecastResponse run, ForecastPoint point) => Total(run, point, k => k.HoldsCash());

    public static long Total(RunForecastResponse run, ForecastPoint point, Func<AccountKind, bool> which) => run.Accounts.Zip(point.BalancesCents).Where(b => which(b.First.Kind)).Sum(b => b.Second);

    /// <summary>The days a row's events are from: those after the row before.</summary>
    public (DateOnly From, DateOnly To) Days(int row) => (row == 0 ? Dates[0] : row == 1 ? Dates[0] : Dates[row - 1].AddDays(1), Dates[row]);

    public string RowName(int row) => row == 0 ? "Today" : MonthName(Dates[row]);

    public static string MonthName(DateOnly day) => day.ToString("MMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>One person's part of the household's forecast, for its graphs and tables.</summary>
/// <param name="Order">Their place, from 1, which gives their colour, shape and dashes.</param>
/// <param name="Points">On the same dates as the household's, with balances in the same order.</param>
public sealed record PersonAhead(Person Person, int Order, IReadOnlyList<ForecastPoint> Points)
{
    public string Name => Person.DisplayName;

    /// <summary>The points that are drawn.</summary>
    public ForecastShown Shown { get; } = new(Points);

    /// <summary>Their line in app.css.</summary>
    public string Line => Order <= 3 ? $"s-p{Order}" : "s-other";

    /// <summary>What gives everything within it their colour in app.css.</summary>
    public string Look => LookOf(Order);

    public static string LookOf(int order) => order is >= 1 and <= 3 ? $"of-p{order}" : "of-other";

    public static IReadOnlyList<PersonAhead> Of(RunForecastResponse run, HouseholdNames names) =>
        [.. run.People.Join(names.People, p => p.PersonId, p => p.Id, (part, person) => new PersonAhead(person, names.OrderOf(person.Id), part.Points)).OrderBy(p => p.Order)];
}

/// <summary>What is turned on or off on the forecast itself, kept in a cookie for this browser, as <see cref="Theme"/> is. It is the setting's own, so no cookie is what the person or the home chose.</summary>
internal static class ForecastSwitch
{
    public static void Save(HttpContext context, Setting<string> setting, bool on)
    {
        var options = new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, IsEssential = true };
        context.Response.Cookies.Append(setting.Cookie!, on ? ProsperaSettings.On : ProsperaSettings.Off, options);
    }
}
