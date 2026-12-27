using Prospera.Contracts.V1;
using Case = Prospera.Contracts.V1.ScenarioChange.ChangeOneofCase;

namespace Prospera.Server.Web;

/// <summary>What a scenario's changes do, in words, with what each figure becomes.</summary>
internal sealed class ScenarioText(ScenarioHousehold home)
{
    /// <summary>What it does, and then when and from what.</summary>
    public (string What, string When) Of(ScenarioChange change)
    {
        switch (change.ChangeCase)
        {
            case Case.SetRate:
                var rate = change.SetRate;
                var before = ScenarioDefaults.RateOf(Account(rate.AccountId), home.Today);
                return ($"{Name(rate.AccountId)} at {RateText.Format(rate.RateBp)}", $"{(before is { } was ? $"It is {RateText.Format(was)} now. " : "")}From {DayText.Short(rate.From)}");
            case Case.ShiftRates:
                var shift = change.ShiftRates;
                var whose = shift.Scope switch { RateScope.VariableLoans => "Variable loan rates", RateScope.Savings => "Savings rates", _ => "Variable loan and savings rates" };
                return ($"{whose} {Points(shift.DeltaBp)}", $"From {DayText.Short(shift.From)}");
            case Case.SetRepayment:
                var repay = change.SetRepayment;
                return ($"Repay {MoneyText.Format(repay.RepaymentCents)} {(repay.Frequency == Frequency.Unspecified ? "each time" : Often(repay.Frequency))} on {Name(repay.LoanId)}",
                    $"{(Account(repay.LoanId)?.Repaid is { } now ? $"It is {MoneyText.Format(now)} now. " : "")}From {DayText.Short(repay.From)}");
            case Case.SetRepaymentType:
                var type = change.SetRepaymentType;
                return type.RepaymentType == RepaymentType.InterestOnly
                    ? ($"Pay only the interest on {Name(type.LoanId)}", $"{Between(type.From, type.InterestOnlyUntil)}{Ends(type)}")
                    : ($"Pay interest and part of the loan on {Name(type.LoanId)}", $"From {DayText.Short(type.From)}");
            case Case.Refinance:
                var refinance = change.Refinance;
                return ($"Refinance {Name(refinance.LoanId)} at {RateText.Format(refinance.RateBp)}",
                    $"On {DayText.Short(refinance.On)}, paid off by {DayText.Short(refinance.TermEnds)}{(refinance.CostsCents > 0 ? $", costing {MoneyText.Format(refinance.CostsCents)}" : "")}");
            case Case.OneOff:
                var once = change.OneOff;
                return ($"{once.Name}: {MoneyText.Format(once.AmountCents)}", $"On {DayText.Short(once.On)}, {(once.FromAccountId.Length, once.ToAccountId.Length) switch
                {
                    (0, _) => $"new money into {Name(once.ToAccountId)}",
                    (_, 0) => $"spent from {Name(once.FromAccountId)}",
                    _ => $"from {Name(once.FromAccountId)} to {Name(once.ToAccountId)}",
                }}");
            case Case.AddFlow:
                var flow = change.AddFlow;
                var what = flow.Kind switch
                {
                    RecurringKind.Income => $"Income into {Name(flow.AccountId)}",
                    RecurringKind.Transfer => $"A transfer from {Name(flow.AccountId)} to {Name(flow.ToAccountId)}",
                    _ => $"A bill from {Name(flow.AccountId)}",
                };
                var rises = flow.Indexation switch { Indexation.Inflation => ", rising with inflation", Indexation.Wages => ", rising with wages", Indexation.Own => $", rising {RateText.Format(flow.OwnRateBp)} a year", _ => "" };
                return flow.Frequency == Frequency.Once ? ($"Add {flow.Name}: {MoneyText.Format(flow.AmountCents)} once", $"{what} on {DayText.Short(flow.First)}")
                    : ($"Add {flow.Name}: {MoneyText.Format(flow.AmountCents)} {Often(flow.Frequency)}", $"{what}, {Lower(Between(flow.First, flow.Last))}{rises}");
            case Case.ChangeFlow:
                var altered = change.ChangeFlow;
                var item = Item(altered.FlowId);
                return altered.HasPercentBp ? ($"{item?.Name ?? Gone(change)} {MoreOrLess(altered.PercentBp)}", $"{Becomes(item?.Cents, altered.PercentBp)}From {DayText.Short(altered.From)}")
                    : ($"{item?.Name ?? Gone(change)} becomes {MoneyText.Format(altered.AmountCents)}", $"{(item is null ? "" : $"It is {MoneyText.Format(item.Cents)} now. ")}From {DayText.Short(altered.From)}");
            case Case.EndFlow:
                var ended = Item(change.EndFlow.FlowId);
                return ($"No more {ended?.Name ?? Gone(change)}", $"{(ended is null ? "" : $"It is {MoneyText.Format(ended.Cents)} {Often(ended.Frequency)} now. ")}From {DayText.Short(change.EndFlow.On)}");
            case Case.ChangeSpending:
                var spending = change.ChangeSpending;
                var all = spending.SpendingId.Length == 0;
                var on = all ? home.AllSpending : home.Spending.FirstOrDefault(s => s.Id == spending.SpendingId);
                var name = all ? "all spending" : on?.Name ?? Gone(change);
                return spending.HasPercentBp ? ($"Spend {MoreOrLess(spending.PercentBp)} on {name}", $"{Spends(on, spending.PercentBp)}{Between(spending.From, spending.To)}")
                    : ($"Spend {MoneyText.Format(spending.WeeklyCents)} a week on {name}", $"{(on is null ? "" : $"It is {MoneyText.Format(on.WholeCents)} now{(on.WholeCents > on.WeeklyCents ? ", with the bills and repayments in it" : "")}. ")}{Between(spending.From, spending.To)}");
            case Case.ChangePay:
                var pay = change.ChangePay;
                var of = Item(pay.PayId);
                var called = of?.Name ?? Gone(change);
                var paid = pay.HasPercentBp && pay.PercentBp == 0 ? $"No pay from {called}"
                    : (pay.HasGrossYearlyCents ? $"{called} becomes {MoneyText.Dollars(pay.GrossYearlyCents)} a year" : called) + (pay.HasPercentBp ? $"{(pay.HasGrossYearlyCents ? "," : "")} working {RateText.Format(pay.PercentBp)} of it" : "");
                return (paid, $"{(of is null ? "" : $"It is {MoneyText.Dollars(of.Cents)} a year before tax now. ")}{Between(pay.From, pay.To)}{(IsOwnNetScaled(pay, of) ? ". A study loan (HELP) repayment isn't worked out again" : "")}");
            case Case.AddPay:
                var job = change.AddPay;
                var earner = home.Names.People.FirstOrDefault(p => p.Id == job.PersonId)?.DisplayName ?? "someone since deleted";
                return job.Frequency == Frequency.Once ? ($"Add {job.Name}: {MoneyText.Dollars(job.GrossYearlyCents)} once", $"Before tax, to {earner} on {DayText.Short(job.First)}")
                    : ($"Add {job.Name}: {MoneyText.Dollars(job.GrossYearlyCents)} a year", $"Before tax, paid {Often(job.Frequency)} to {earner}. {Between(job.First, job.Last)}");
            case Case.BuyCar:
                var car = change.BuyCar;
                return ($"Buy {car.Name} for {MoneyText.Dollars(car.PriceCents)}", $"On {DayText.Short(car.On)}{Paid(car.PriceCents, car.DepositCents, 0, car.RateBp, car.Months % 12 == 0 ? $"{car.Months / 12} years" : $"{car.Months} months")}");
            case Case.BuyProperty:
                var property = change.BuyProperty;
                return ($"Buy {property.Name} for {MoneyText.Dollars(property.PriceCents)}",
                    $"On {DayText.Short(property.On)}{Paid(property.PriceCents, property.DepositCents, property.CostsCents, property.RateBp, $"{property.Years} years")}{(property.Investment ? $". Rent {MoneyText.Dollars(property.WeeklyRentCents)} a week" : "")}");
            case Case.SetAssumption:
                var assumed = change.SetAssumption;
                return ($"{NameOf(assumed.Assumption)} of {RateText.Format(assumed.ValueBp)} a year", $"It is {RateText.Format(NowOf(assumed.Assumption, home.Assumptions))} on today's plan. For the whole forecast");
            default:
                return (change.Summary, "");
        }
    }

    public static string NameOf(AssumptionKey key) => key switch
    {
        AssumptionKey.Inflation => "Inflation",
        AssumptionKey.WageGrowth => "Wage growth",
        AssumptionKey.PropertyGrowth => "Property growth",
        AssumptionKey.SharesGrowth => "Shares growth",
        AssumptionKey.SuperGrowth => "Super growth",
        _ => "Vehicle growth",
    };

    public static int NowOf(AssumptionKey key, Assumptions assumptions) => key switch
    {
        AssumptionKey.Inflation => assumptions.InflationBp,
        AssumptionKey.WageGrowth => assumptions.WageGrowthBp,
        AssumptionKey.PropertyGrowth => assumptions.PropertyGrowthBp,
        AssumptionKey.SharesGrowth => assumptions.SharesGrowthBp,
        AssumptionKey.SuperGrowth => assumptions.SuperGrowthBp,
        _ => assumptions.VehicleGrowthBp,
    };

    /// <summary>"10% less", from what is left of the old amount.</summary>
    public static string MoreOrLess(int percentBp) => percentBp == 10_000 ? "the same" : $"{AccountText.Percent(Math.Abs(percentBp - 10_000))}% {(percentBp < 10_000 ? "less" : "more")}";

    private static string Points(int bp) => $"{(bp < 0 ? "down" : "up")} {AccountText.Percent(Math.Abs(bp))} percentage points";

    private static string Becomes(long? cents, int percentBp, string each = "") =>
        cents is { } now ? $"{MoneyText.Format(now)}{each} becomes {MoneyText.Format(Prospera.Forecasting.Rates.Portion(now, percentBp, 10_000))}. " : "";

    /// <summary>A percentage changes only what bills and repayments leave: "$50.00 of the $200.00 a week can change; it becomes $25.00."</summary>
    private static string Spends(ScenarioSpending? on, int percentBp) =>
        on is null or { WholeCents: 0 } ? ""
        : on.WeeklyCents >= on.WholeCents ? Becomes(on.WeeklyCents, percentBp, " a week")
        : on.WeeklyCents <= 0 ? $"None of the {MoneyText.Format(on.WholeCents)} a week can change: bills and repayments take it all. "
        : $"{MoneyText.Format(on.WeeklyCents)} of the {MoneyText.Format(on.WholeCents)} a week can change; it becomes {MoneyText.Format(Prospera.Forecasting.Rates.Portion(on.WeeklyCents, percentBp, 10_000))}. ";

    /// <summary>The repayment that switching to interest only ends: the latest that another change sets before then, or else the loan's own.</summary>
    private string Ends(SetRepaymentTypeChange type)
    {
        var before = home.Changes.Where(c => c.ChangeCase == Case.SetRepayment && c.SetRepayment.LoanId == type.LoanId && c.SetRepayment.From.ToDay() < type.From.ToDay()).LastOrDefault();
        return (before?.SetRepayment.RepaymentCents ?? Account(type.LoanId)?.Terms?.Loan?.SetRepaymentCents) is > 0 and var set
            ? $". The {MoneyText.Format(set)} you chose to repay each time ends then." : "";
    }

    private static string Paid(long price, long deposit, long costs, int rateBp, string term)
    {
        var down = deposit > 0 ? $" with {MoneyText.Dollars(deposit)} down" : "";
        var loan = price > deposit ? $"{(down.Length > 0 ? " and" : " with")} a {MoneyText.Dollars(price - deposit)} loan at {RateText.Format(rateBp)} over {term}" : "";
        return $"{down}{loan}{(costs > 0 ? $", and {MoneyText.Dollars(costs)} in costs" : "")}";
    }

    /// <summary>
    /// Less of a pay is worked while its own pay after tax is used, not an estimate. What a payslip took for a study loan is in that, and is only
    /// scaled with it, though less is owed on lower pay, or nothing. Another salary is estimated, without a study loan.
    /// </summary>
    private bool IsOwnNetScaled(ChangePayChange pay, ScenarioItem? of) => of is { HasOwnNet: true } && pay is { HasPercentBp: true, PercentBp: > 0 and < 10_000, HasGrossYearlyCents: false }
        && !home.Changes.Any(c => c.ChangePay is { HasGrossYearlyCents: true } other && other.PayId == pay.PayId && other.From.ToDay() <= pay.From.ToDay());

    private static string Between(Google.Type.Date from, Google.Type.Date? to) => to is null ? $"From {DayText.Short(from)}" : $"From {DayText.Short(from)} to {DayText.Short(to)}";
    private static string Lower(string text) => char.ToLowerInvariant(text[0]) + text[1..];
    private static string Often(Frequency frequency) => Lower(frequency.Words());

    /// <summary>For something that has been deleted: the API's own words still have its name.</summary>
    private static string Gone(ScenarioChange change) => change.Summary.Contains(' ', StringComparison.Ordinal) ? change.Summary[(change.Summary.IndexOf(' ', StringComparison.Ordinal) + 1)..] : "something since deleted";

    private ScenarioItem? Item(string id) => home.Items.FirstOrDefault(i => i.Id == id);
    private ScenarioAccount? Account(string id) => home.Loans.Concat(home.Savings).FirstOrDefault(a => a.Id == id);
    private string Name(string id) => home.Names.Account(id)?.Name ?? Account(id)?.Name ?? "an account since deleted";
}
