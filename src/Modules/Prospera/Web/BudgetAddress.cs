using System.Globalization;
using Microsoft.AspNetCore.Http.Extensions;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>
/// Which budget and which week or month the budget pages show, as their query says it: <c>?budget=</c> a person's id,
/// <c>view=month</c> and <c>date=</c> any day in it. What is left out is
/// today, and the budget and period that Budget opens on for whoever looks.
/// </summary>
/// <param name="Budget">The budget shown.</param>
/// <param name="View">A week or a month.</param>
/// <param name="Date">A day in it.</param>
/// <param name="Today">Today, for the household.</param>
/// <param name="Opens">What an address without a budget or a view shows them.</param>
public sealed record BudgetAddress(Budget Budget, BudgetView View, DateOnly Date, DateOnly Today, BudgetOpens Opens)
{
    public const string Page = "/prospera/week";

    /// <summary>Reads a page's query. A budget that isn't there is <see cref="ApiNotFoundException"/>; a date that can't be read is today.</summary>
    public static BudgetAddress Of(IQueryCollection query, IReadOnlyList<Budget> budgets, DateOnly today, BudgetOpens opens)
    {
        var wanted = query["budget"].FirstOrDefault() is { Length: > 0 } said ? said : opens.Budget;
        var budget = budgets.FirstOrDefault(b => BudgetOpens.Slug(b) == wanted) ?? throw new ApiNotFoundException();
        return Of(query, budget, today, opens);
    }

    public static BudgetAddress Of(IQueryCollection query, Budget budget, DateOnly today, BudgetOpens opens)
    {
        // The API plans at most ten years ahead, and a year either way must stay a date.
        var known = DayText.TryParse(query["date"].FirstOrDefault(), out var date) && date.Year > 1900 && date <= today.AddYears(10);
        return new(budget, query["view"].FirstOrDefault() switch { ProsperaSettings.Month => BudgetView.Month, ProsperaSettings.Week => BudgetView.Week, _ => opens.View }, known ? date : today, today, opens);
    }

    public bool IsMonth => View == BudgetView.Month;

    public DateOnly From => IsMonth ? BudgetCalendar.MonthOf(Date).First : BudgetCalendar.WeekStart(Date, Budget.WeekStarts.ToDay());

    public DateOnly To => IsMonth ? BudgetCalendar.MonthOf(Date).Last : From.AddDays(6);

    /// <summary>Whether it is the week or month that today is in.</summary>
    public bool IsNow => From <= Today && Today <= To;

    /// <summary>The week or month before or after.</summary>
    public BudgetAddress Step(int periods) => this with { Date = IsMonth ? Date.AddMonths(periods) : Date.AddDays(7 * periods) };

    public string Url => Page + Query();

    public string Envelope(string id) => $"{Page}/envelopes/{id}{Query()}";

    /// <summary>The transactions behind one of the budget's figures, or behind them all.</summary>
    public string Lines(LineKind kind) => $"{Page}/transactions{Query(("kind", BudgetText.Slug(kind)))}";

    /// <summary>The query, and anything else to say in it.</summary>
    public string Query(params IEnumerable<(string Name, string Value)> more)
    {
        IEnumerable<(string Name, string Value)> own =
        [
            ("budget", BudgetOpens.Slug(Budget) == Opens.Budget ? "" : BudgetOpens.Slug(Budget)), ("view", View == Opens.View ? "" : IsMonth ? ProsperaSettings.Month : ProsperaSettings.Week),
            ("date", IsNow ? "" : DayText.ForInput(Date)),
        ];
        return new QueryBuilder(own.Concat(more).Where(p => p.Value.Length > 0).Select(p => KeyValuePair.Create(p.Name, p.Value))).ToQueryString().ToString();
    }
}

/// <summary>The budget and the period that Budget opens on for someone, as they chose (<see cref="ProsperaSettings.BudgetOpens"/>).</summary>
/// <param name="Budget">As an address says it: <see cref="Slug"/>.</param>
public sealed record BudgetOpens(string Budget, BudgetView View)
{
    /// <summary>For whoever asks. Someone whose own budget has no accounts has nothing to see there yet, so it is the joint one.</summary>
    public static BudgetOpens Of(HttpContext context, IReadOnlyList<Budget> budgets)
    {
        var (settings, me) = (context.RequestServices.GetRequiredService<ISettings>(), context.RequestServices.GetRequiredService<PageState>().Me?.Person?.Id);
        var own = settings.Get(ProsperaSettings.BudgetOpens, context) == ProsperaSettings.Mine ? budgets.FirstOrDefault(b => b.PersonId.Length > 0 && b.PersonId == me && b.AccountIds.Count > 0) : null;
        return new(own is null ? ProsperaSettings.Joint : Slug(own), settings.Get(ProsperaSettings.BudgetPeriod, context) == ProsperaSettings.Month ? BudgetView.Month : BudgetView.Week);
    }

    /// <summary>"joint", or whose it is.</summary>
    public static string Slug(Budget budget) => budget.PersonId.Length == 0 ? ProsperaSettings.Joint : budget.PersonId;
}

/// <summary>What the budget pages call things.</summary>
internal static class BudgetText
{
    /// <summary>Where money comes from or goes to in a move that has one envelope.</summary>
    public const string NoJob = "Money not given a job";

    /// <summary>What a line counts as, in the addresses of the transactions behind a figure.</summary>
    public static string Slug(LineKind kind) => kind switch
    {
        LineKind.Income => "income",
        LineKind.ContributionIn => "contributions-in",
        LineKind.ContributionOut => "contributions-out",
        LineKind.Envelope => "envelopes",
        LineKind.NoEnvelope => "no-envelope",
        LineKind.Unsorted => "unsorted",
        LineKind.PaidBy => "paid-by",
        LineKind.PaidFor => "paid-for",
        LineKind.PaidBack => "paid-back",
        _ => "",
    };

    public static LineKind KindOf(string? slug) => Enum.GetValues<LineKind>().FirstOrDefault(k => Slug(k) == slug);

    public static string Name(LineKind kind) => kind switch
    {
        LineKind.Income => "Income",
        LineKind.ContributionIn => "Contributions in",
        LineKind.ContributionOut => "Contributions out",
        LineKind.Envelope => "Spent from envelopes",
        LineKind.NoEnvelope => "Not in an envelope",
        LineKind.Unsorted => "Not yet sorted",
        LineKind.PaidBy => "Paid by another budget's accounts",
        LineKind.PaidFor => "Paid for another budget",
        LineKind.PaidBack => "Paid back",
        _ => "Everything counted",
    };

    /// <summary>What a row of planned against actual is called.</summary>
    public static string Row(LineKind kind) => kind == LineKind.Envelope ? "Envelopes" : Name(kind);

    /// <summary>What was planned and what happened. Spending has no plan outside an envelope.</summary>
    public static IEnumerable<(LineKind Kind, long? Planned, long Cents)> Actual(BudgetPeriod period) =>
        new (LineKind Kind, long? Planned, long Cents)[]
        {
            (LineKind.Income, period.IncomePlannedCents, period.IncomeActualCents),
            (LineKind.ContributionIn, period.ContributionsInPlannedCents, period.ContributionsInActualCents),
            (LineKind.ContributionOut, period.ContributionsOutPlannedCents, period.ContributionsOutActualCents),
            (LineKind.Envelope, period.Envelopes.Sum(e => e.BudgetCents), period.Envelopes.Sum(e => e.SpentCents)),
            (LineKind.NoEnvelope, null, period.NoEnvelopeCents), (LineKind.Unsorted, null, period.UnsortedCents),
            (LineKind.PaidBy, null, period.Between.Sum(b => b.PaidByCents)), (LineKind.PaidFor, null, period.Between.Sum(b => b.PaidForCents)), (LineKind.PaidBack, null, period.Between.Sum(b => b.PaidBackCents)),
        }.Where(a => a.Cents != 0 || (a.Planned ?? 0) != 0 || a.Kind is LineKind.Income or LineKind.Envelope);

    public static string Name(EnvelopeKind kind) => kind == EnvelopeKind.SetAside ? "Set aside" : "Spending";

    /// <summary>"the joint budget" or "Alex's budget", from the name the budget has.</summary>
    public static string Budget(string? name) => name is null or "Joint" ? "the joint budget" : $"{name}'s budget";

    /// <summary>"This week", "This month", "Week of 14 December 2026" or "November 2026".</summary>
    public static string Title(BudgetAddress at) => (at.IsNow, at.IsMonth) switch
    {
        (true, false) => "This week",
        (true, true) => "This month",
        (false, true) => at.From.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
        _ => $"Week of {at.From.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}",
    };

    /// <summary>"Monday 21 to Sunday 27 December 2026. Today is Friday."</summary>
    public static string Days(BudgetAddress at)
    {
        var format = at.IsMonth ? "d" : "dddd d";
        var start = at.From.Year != at.To.Year ? format + " MMMM yyyy" : at.From.Month != at.To.Month ? format + " MMMM" : format;
        // A lone "d" means the short date pattern.
        var from = at.From.ToString(start == "d" ? "%d" : start, CultureInfo.InvariantCulture);
        var days = $"{from} to {at.To.ToString(format + " MMMM yyyy", CultureInfo.InvariantCulture)}";
        return at.IsNow ? $"{days}. Today is {at.Today.ToString(at.IsMonth ? "dddd d MMMM" : "dddd", CultureInfo.InvariantCulture)}." : days;
    }

    /// <summary>"this week", "in November" or "that week", to end a sentence.</summary>
    public static string Within(BudgetAddress at) => at.IsMonth ? $"in {MonthName(at.From)}" : at.IsNow ? "this week" : "that week";

    public static string MonthName(DateOnly day) => day.ToString("MMMM", CultureInfo.InvariantCulture);

    /// <summary>"25 Dec", where the year is plain.</summary>
    public static string Day(DateOnly day) => day.ToString("d MMM", CultureInfo.InvariantCulture);

    /// <summary>"Spent $40.00". Refunds and rebates can come to more than what was spent, and then it says that.</summary>
    public static string Spent(long cents) => cents < 0 ? $"{MoneyText.Format(-cents)} more came back than was spent" : $"Spent {MoneyText.Format(cents)}";

    public static string Percent(double part) => (100 * Math.Clamp(part, 0, 1)).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>What moving money did to one envelope, such as "moved to Eating out", to follow the amount. Empty when nothing moved.</summary>
    /// <param name="line">The envelope's figures.</param>
    /// <param name="moves">The budget's moves in the period.</param>
    /// <param name="names">What the budget's envelopes are called, by id.</param>
    public static string Moved(EnvelopeLine line, IEnumerable<EnvelopeMove> moves, IReadOnlyDictionary<string, string> names)
    {
        if (line.MovedCents == 0) return "";
        var own = moves.Where(m => m.FromEnvelopeId == line.EnvelopeId || m.ToEnvelopeId == line.EnvelopeId).ToList();
        var into = line.MovedCents > 0;
        var others = own.Select(m => m.ToEnvelopeId == line.EnvelopeId ? m.FromEnvelopeId : m.ToEnvelopeId).Distinct().ToList();
        // One place can be named only when it accounts for all of it: what a stopped envelope held goes out without a move.
        var all = own.Sum(m => m.ToEnvelopeId == line.EnvelopeId ? m.AmountCents : -m.AmountCents) == line.MovedCents;
        if (!all || others.Count != 1) return into ? "moved in" : "moved out";
        var other = others[0].Length == 0 ? "money not given a job" : names.GetValueOrDefault(others[0], "another envelope");
        return into ? $"moved in from {other}" : $"moved to {other}";
    }
}
