using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What the forecast goes by for one account, in words.</summary>
internal static class TermsText
{
    /// <summary>The panel that asks for it, and every link to it.</summary>
    public static string Title(Account account, bool isSet) => (account.Kind.Terms(), isSet) switch
    {
        (TermsKind.Loan, true) => "Change rate and repayment",
        (TermsKind.Loan, _) => "Add the rate and term",
        (TermsKind.Savings, true) => "Change its interest rate",
        (TermsKind.Savings, _) => "Add its interest rate",
        (TermsKind.Card, true) => "Change how it is paid",
        (TermsKind.Card, _) => "Add how it is paid",
        (_, true) => "Change its growth rate",
        _ => "Use a rate of its own",
    };

    /// <summary>The assumption an account goes by when it has no rate of its own; null when there is none for its kind.</summary>
    public static int? Assumed(AccountKind kind, Assumptions assumed) => kind switch
    {
        AccountKind.Property => assumed.PropertyGrowthBp,
        AccountKind.Shares => assumed.SharesGrowthBp,
        AccountKind.Super => assumed.SuperGrowthBp,
        AccountKind.Vehicle => assumed.VehicleGrowthBp,
        _ => null,
    };

    public static string Without(Account account, Assumptions assumed) => account.Kind.Terms() switch
    {
        TermsKind.Loan => "Without its rate and term, the forecast can only make a rough guess at when this loan is paid off and what it costs. This is the most useful detail to add.",
        TermsKind.Savings when account.Kind == AccountKind.Offset => "The forecast counts no interest on it. Add a rate if it is paid some on the days it isn't linked to a loan.",
        TermsKind.Savings => "Without its rate, the forecast can't work out the interest it earns.",
        TermsKind.Card => "Without how it is paid, the forecast can't follow what is owed on this card.",
        _ => Assumed(account.Kind, assumed) is { } rate
            ? $"The forecast changes its value by {RateText.Format(rate)} a year, which is the assumption for {AccountText.Name(account.Kind).ToLowerInvariant()}. Give it a rate of its own if you know better."
            : "The forecast keeps its value as it is. Give it a rate if it gains or loses value.",
    };

    /// <summary>What was entered, a line for each.</summary>
    public static IEnumerable<(string Label, string Value)> Lines(AccountTerms terms, HouseholdNames names, DateOnly today)
    {
        switch (terms.TermsCase)
        {
            case AccountTerms.TermsOneofCase.Loan when terms.Loan is { } loan:
                foreach (var line in RateLines(loan.Rates, today)) yield return line;
                if (loan.FixedUntil is { } fixedUntil) yield return ("Fixed until", DayText.Short(fixedUntil));
                yield return ("Repayments cover", loan.RepaymentType == RepaymentType.InterestOnly
                    ? loan.InterestOnlyUntil is { } until ? $"Only the interest, until {DayText.Short(until)}" : "Only the interest" : "Interest and part of the loan");
                yield return ("Repaid", $"{(loan.SetRepaymentCents == 0 ? "The minimum" : MoneyText.Format(loan.SetRepaymentCents))}, {loan.RepaymentFrequency.Words().ToLowerInvariant()}");
                yield return ("Repaid from", names.AccountName(loan.PaidFromAccountId));
                yield return ("A repayment is on", DayText.Short(loan.FirstRepayment));
                yield return ("Paid off by", DayText.Short(loan.TermEnds));
                if (loan.OffsetPeriods.Periods.Where(p => !p.IsOver(today)).Select(p => OffsetText.Named(names.AccountName(p.AccountId), p, today)).ToList() is { Count: > 0 } offsets) yield return ("Offset by", AccountText.List(offsets));
                yield return ("Interest is charged on", $"Day {loan.ChargeDay} of the month");
                break;
            case AccountTerms.TermsOneofCase.Savings when terms.Savings is { } savings:
                foreach (var line in RateLines(savings.Rates, today)) yield return line;
                if (savings.BonusBp > 0) yield return ("Bonus rate", $"{RateText.Format(savings.BonusBp)}, {Words(savings.BonusRule).ToLowerInvariant()}");
                break;
            case AccountTerms.TermsOneofCase.Card when terms.Card is { } card:
                yield return ("Paid", card.PaidInFull ? "The whole statement each month" : $"{MoneyText.Format(card.SetPaymentCents)} a month");
                if (!card.PaidInFull) yield return ("Interest rate", $"{RateText.Format(card.RateBp)} a year");
                yield return ("Statement closes", $"Day {card.StatementDay} of the month");
                yield return ("Payment is due", $"Day {card.DueDay} of the month");
                yield return ("Paid from", names.AccountName(card.PaidFromAccountId));
                break;
            case AccountTerms.TermsOneofCase.Growth when terms.Growth is { } growth:
                yield return ("Change in value", $"{RateText.Format(growth.YearlyRateBp)} a year");
                if (growth.IncomeYieldBp > 0)
                {
                    yield return ("Dividends", $"{RateText.Format(growth.IncomeYieldBp)} a year");
                    yield return ("Dividends are", growth.IncomePaidToAccountId.Length == 0 ? "Reinvested" : $"Paid into {names.AccountName(growth.IncomePaidToAccountId)}");
                }

                break;
        }
    }

    private static IEnumerable<(string, string)> RateLines(IReadOnlyList<RateStep> rates, DateOnly today)
    {
        var now = RateText.On(rates, today);
        if (now is not null) yield return ("Interest rate", $"{RateText.Format(now.RateBp)} a year");
        foreach (var later in rates.Where(r => r.From.ToDay() > today && r != now)) yield return ($"From {DayText.Short(later.From)}", $"{RateText.Format(later.RateBp)} a year");
    }

    public static string Words(BonusRule rule) => rule switch { BonusRule.Always => "Every month", BonusRule.WhenBalanceGrew => "In months the balance grew", _ => "Never" };
}
