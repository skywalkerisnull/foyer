using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;

namespace Prospera.Server.Web;

/// <summary>Scenarios beside today's plan: over the period asked for, and over thirty years for when loans are gone and goals are reached.</summary>
/// <param name="Plan">Today's plan, which the API calls the baseline.</param>
/// <param name="Results">One for each combination asked for.</param>
public sealed record ScenarioComparison(ScenarioResult Plan, IReadOnlyList<ScenarioOutcome> Results)
{
    private const int Longest = 30;

    /// <param name="years">0 for as many as the assumptions say.</param>
    public static async Task<ScenarioComparison> RunAsync(ProsperaApiClient api, int years, IReadOnlyList<IReadOnlyList<string>> combinations, CancellationToken ct)
    {
        Task<CompareScenariosResponse> AskAsync(int over) => api.CompareScenariosAsync(new() { Years = over, Combinations = { combinations.Select(c => new Combination { ScenarioIds = { c } }) } }, ct);
        var asked = AskAsync(years);
        var longest = years == Longest ? asked : AskAsync(Longest);
        await Task.WhenAll(asked, longest);
        var (near, far) = (await asked, await longest);
        return new(near.Baseline, [.. near.Combinations.Zip(far.Combinations, (r, l) => new ScenarioOutcome(near.Baseline, r, LoansOf(far.Baseline), LoansOf(l), far.Baseline.Forecast.End.ToDay(), far.Baseline, l))]);
    }

    private static IReadOnlyList<DebtCleared> LoansOf(ScenarioResult result)
    {
        var loans = result.Forecast.Accounts.Where(a => a.Kind.Terms() == TermsKind.Loan).Select(a => a.Id).ToHashSet();
        return [.. result.Summary.Debts.Where(d => loans.Contains(d.AccountId))];
    }
}

/// <summary>How one combination of scenarios differs from today's plan.</summary>
/// <param name="PlanLoans">When each loan is gone on today's plan, looking thirty years ahead.</param>
/// <param name="Loans">The same with the scenarios.</param>
/// <param name="Horizon">The last day of those thirty years.</param>
/// <param name="FarPlan">Today's plan over those thirty years.</param>
/// <param name="Far">The same with the scenarios.</param>
public sealed record ScenarioOutcome(ScenarioResult Plan, ScenarioResult Result, IReadOnlyList<DebtCleared> PlanLoans, IReadOnlyList<DebtCleared> Loans, DateOnly Horizon,
    ScenarioResult FarPlan, ScenarioResult Far)
{
    private const long WorthSaying = 100_00;

    /// <summary>When each goal is reached on today's plan, looking ten years ahead whatever the period.</summary>
    public IReadOnlyList<GoalAhead> PlanGoals => FarPlan.Summary.Goals;

    /// <summary>The same with the scenarios.</summary>
    public IReadOnlyList<GoalAhead> Goals => Far.Summary.Goals;

    public DateOnly End => Result.Forecast.End.ToDay();

    public long NetWorth => Result.Summary.NetWorthDifferenceCents;

    public long Interest => Result.Summary.InterestChargedCents - Plan.Summary.InterestChargedCents;

    public long LowestCash => Result.Summary.LowestCashCents - Plan.Summary.LowestCashCents;

    /// <summary>"$12,300 better off." or that there's no difference.</summary>
    public string NetWorthInWords() => ToTheDollar(NetWorth) switch { 0 => "no difference.", > 0 => $"{MoneyText.Dollars(NetWorth)} better off.", _ => $"{MoneyText.Dollars(-NetWorth)} worse off." };

    /// <summary>"The least cash you'd have is $62,900, on 5 Mar 2027: $4,000 less than on today's plan."</summary>
    public string CashInWords()
    {
        var (cents, on) = (Result.Summary.LowestCashCents, DayText.Short(Result.Summary.LowestCashOn));
        var against = ToTheDollar(LowestCash) == 0 ? "the same as on today's plan" : $"{MoneyText.Dollars(Math.Abs(LowestCash))} {(LowestCash < 0 ? "less" : "more")} than on today's plan";
        return cents < 0 ? $"Your cash would run out, reaching {MoneyText.Dollars(cents)} on {on}: {against}." : $"The least cash you'd have is {MoneyText.Dollars(cents)}, on {on}: {against}.";
    }

    /// <summary>
    /// How much of the difference is only an envelope spending less because a higher repayment comes out of it, or more because a
    /// lower one leaves more in it: "$2,141 of this is spending less from the Home loan envelope, because the higher repayment
    /// comes out of it." Under $100 isn't worth saying.
    /// </summary>
    public IReadOnlyList<string> Spared()
    {
        return [.. new[] { Say(Result.Summary.Spared.Where(s => s.Cents > 0).ToList()), Say(Result.Summary.Spared.Where(s => s.Cents < 0).ToList()) }.OfType<string>()];

        string? Say(IReadOnlyList<EnvelopeSpared> envelopes)
        {
            var cents = envelopes.Sum(e => e.Cents);
            if (Math.Abs(cents) < WorthSaying) return null;
            var (amount, less) = (MoneyText.Dollars(Math.Abs(cents)), cents > 0);
            var from = FromEnvelopes([.. envelopes.Select(e => e.Name)], less);
            if (Math.Sign(cents) == Math.Sign(NetWorth) && Math.Abs(cents) <= Math.Abs(NetWorth)) return $"{amount} of this is spending {(less ? "less" : "more")} {from}";
            var rest = NetWorth - cents;
            return $"{amount} {(less ? "less" : "more")} is spent {from} Without that {(ToTheDollar(rest) == 0 ? "there'd be no difference" : $"you'd be {MoneyText.Dollars(Math.Abs(rest))} {(rest > 0 ? "better off" : "worse off")}")}.";
        }
    }

    /// <summary>"from the Home loan envelope, because the higher repayment comes out of it."</summary>
    /// <param name="less">Whether less is spent from them.</param>
    public static string FromEnvelopes(IReadOnlyList<string> names, bool less) => $"from the {AccountText.List(names)} " + (names.Count == 1, less) switch
    {
        (true, true) => "envelope, because the higher repayment comes out of it.",
        (true, false) => "envelope, because the lower repayment leaves more in it.",
        (false, true) => "envelopes, because the higher repayments come out of them.",
        (false, false) => "envelopes, because the lower repayments leave more in them.",
    };

    /// <summary>When the last loan is gone; null when there are none either way.</summary>
    public string? LoansInWords()
    {
        if (PlanLoans.Count + Loans.Count == 0) return null;
        if (Loans.Count == 0) return "You'd have no loans.";
        var (now, then) = (Gone(PlanLoans), Gone(Loans));
        var end = Month(Horizon);
        if (PlanLoans.Count == 0) return then is { } first ? $"You'd have a loan until {Month(first)}. On today's plan you have none." : $"You'd still have a loan in {end}. On today's plan you have none.";
        return (now, then) switch
        {
            (null, null) => $"You'd still have a loan in {end}, as on today's plan.",
            (null, { } gone) => $"You'd be loan-free in {Month(gone)}. On today's plan you'd still have a loan in {end}.",
            ({ } gone, null) => $"You'd still have a loan in {end}. On today's plan you'd be loan-free in {Month(gone)}.",
            ({ } was, { } gone) when !Differ(was, gone) => $"You'd be loan-free in {Month(gone)}, {(Months(was, gone) == 0 ? "" : "much ")}the same as on today's plan.",
            ({ } was, { } gone) => $"You'd be loan-free in {Month(gone)}, {Apart(was, gone)} than on today's plan.",
        };
    }

    /// <summary>Each loan of today's plan that would be gone on another date. Empty with a single loan, which the sentence above is about.</summary>
    public IReadOnlyList<string> LoanByLoan()
    {
        if (PlanLoans.Union(Loans).Select(l => l.AccountId).Distinct().Count() < 2) return [];
        return
        [
            .. from was in PlanLoans
               join now in Loans on was.AccountId equals now.AccountId
               where was.ClearedOn is not null && now.ClearedOn is not null && Differ(was.ClearedOn.ToDay(), now.ClearedOn.ToDay())
               select $"{now.Name} would be paid off in {Month(now.ClearedOn.ToDay())}, {Apart(was.ClearedOn.ToDay(), now.ClearedOn.ToDay())}",
        ];
    }

    /// <summary>For a table: "Mar 2046", or that it is later than can be seen.</summary>
    public static string LoanFree(IReadOnlyList<DebtCleared> loans, DateOnly horizon) =>
        loans.Count == 0 ? "No loans" : Gone(loans) is { } day ? ForecastShown.MonthName(day) : $"After {ForecastShown.MonthName(horizon)}";

    /// <summary>Loans that what is paid into them clears: "Payments into Car loan stop in May 2027, when it is paid off."</summary>
    public IReadOnlyList<string> PaidOff() =>
        [.. Result.Forecast.Warnings.Where(w => w.Kind == ForecastWarningKind.LoanPaidOff).Select(w => $"Payments into {w.Label} stop in {Month(w.Date.ToDay())}, when it is paid off. The rest of the money stays in the account it came from.")];

    /// <summary>
    /// What today's plan doesn't warn of, and what comes after the period shown: interest only that ends, and accounts that run out. Accounts
    /// below zero within the period are <see cref="BudgetAnswer.BelowZero"/>'s to tell.
    /// </summary>
    public IReadOnlyList<string> Concerns() => [.. Concerned().Select(c => c.Words).Distinct()];

    /// <summary>The same, each in a few words.</summary>
    public IReadOnlyList<string> ConcernBadges() => [.. Concerned().Select(c => c.Badge).Distinct()];

    private IEnumerable<(string Badge, string Words)> Concerned()
    {
        var known = Others(Plan).Select(w => (w.Kind, w.AccountId)).ToHashSet();
        var others = Others(Result).Where(w => w.Kind == ForecastWarningKind.InterestOnlyEnded ? IsNews(w) : !known.Contains((w.Kind, w.AccountId))).Select(w => w.Kind switch
        {
            ForecastWarningKind.LoanNotCleared => ($"{w.Label} not paid off in its term", $"{w.Label} wouldn't be paid off by the end of its term."),
            ForecastWarningKind.BillsPassAmount => ($"{w.Label} needs more each week", $"From {DayText.Short(w.Date)} the bills and repayments in {w.Label} come to {MoneyText.Format(w.Cents)} a week, more than the {MoneyText.Format(w.OfCents)} you set for it. They are paid in full."),
            ForecastWarningKind.InterestOnlyEnded => ($"Repayment changes {DayText.Short(w.Date)}", $"On {DayText.Short(w.Date)}, {w.Label}."),
            ForecastWarningKind.ConcessionalCapPassed => ("Over the super cap", $"{w.Label}."),
            ForecastWarningKind.TaxNotSettled => ("Some tax left out", $"{w.Label}."),
            _ => ("Watch out: see more", $"{w.Label}."),
        });
        return others.Concat(Afterwards().Select(a => (a.Badge, a.Words)));

        // What was left out is told with its reason, and tax years assumed are the same either way.
        static IEnumerable<ForecastWarning> Others(ScenarioResult result) =>
            result.Forecast.Warnings.Where(w => w.Kind is not (ForecastWarningKind.Shortfall or ForecastWarningKind.ChangeLeftOut or ForecastWarningKind.AssumedTaxYear or ForecastWarningKind.LoanPaidOff));
    }

    /// <summary>The first day of what is a concern only after the period shown; null without any.</summary>
    internal DateOnly? FirstConcernAfter() => Afterwards().Select(a => (DateOnly?)a.On).Min();

    private IEnumerable<(DateOnly On, string Badge, string Words)> Afterwards()
    {
        foreach (var jump in Far.Forecast.Warnings.Where(w => w.Kind == ForecastWarningKind.InterestOnlyEnded && w.Date.ToDay() > End && IsNews(w)))
        {
            yield return (jump.Date.ToDay(), $"Repayment changes {DayText.Short(jump.Date)}", $"After the period shown, on {DayText.Short(jump.Date)}, {jump.Label}.");
        }

        foreach (var below in Far.Summary.BelowZero.Where(b => b.From.ToDay() > End))
        {
            var was = FarPlan.Summary.BelowZero.FirstOrDefault(b => b.AccountId == below.AccountId);
            if (was is not null && Months(below.From.ToDay(), was.From.ToDay()) <= 1) continue;
            yield return (below.From.ToDay(), $"{below.Name} runs short from {DayText.Short(below.From)}", $"After the period shown, {below.Name} would go below zero from {DayText.Short(below.From)}. On today's plan {(was is null ? "it never does." : $"it does from {DayText.Short(was.From)}.")}");
        }
    }

    /// <summary>Whether interest only ends on another day than on today's plan, or with a larger repayment after it.</summary>
    private bool IsNews(ForecastWarning ended) =>
        !FarPlan.Forecast.Warnings.Any(w => w.Kind == ended.Kind && w.AccountId == ended.AccountId && w.Date.Equals(ended.Date) && ToTheDollar(w.Cents) >= ToTheDollar(ended.Cents));

    public static string Month(DateOnly day) => day.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public static long ToTheDollar(long cents) => (long)Math.Round(cents / 100m, MidpointRounding.AwayFromZero);

    /// <summary>The day the last of them is gone; null when one still owes at the end.</summary>
    private static DateOnly? Gone(IReadOnlyList<DebtCleared> loans) => loans.Any(l => l.ClearedOn is null) ? null : loans.Max(l => l.ClearedOn.ToDay());

    internal static int Months(DateOnly from, DateOnly to) => 12 * (to.Year - from.Year) + to.Month - from.Month;

    /// <summary>A month either way is only how repayments round.</summary>
    private static bool Differ(DateOnly was, DateOnly now) => Math.Abs(Months(was, now)) > 1;

    internal static string Apart(DateOnly was, DateOnly now)
    {
        var months = Months(was, now);
        var (years, rest) = Math.DivRem(Math.Abs(months), 12);
        return string.Join(" and ", new[] { Of(years, "year"), Of(rest, "month") }.OfType<string>()) + (months < 0 ? " sooner" : " later");

        static string? Of(int count, string unit) => count == 0 ? null : $"{count} {unit}{(count == 1 ? "" : "s")}";
    }
}
