using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The figures that a what-if starts with when nothing of the household's says, as the home chose. The rates are a guess, and the forms say so.</summary>
internal sealed record WhatIfStarts(int RateRiseBp, int CarRateBp, int HomeRateBp, int CarMonths, int DepositPercent, int CostsPercent)
{
    public static WhatIfStarts Of(HomeChoices home) => new(int.Parse(home.Get(ProsperaSettings.WhatIfRate), CultureInfo.InvariantCulture), 100 * home.Get(ProsperaSettings.CarLoanGuess), 100 * home.Get(ProsperaSettings.HomeLoanGuess),
        home.Get(ProsperaSettings.WhatIfCarMonths), home.Get(ProsperaSettings.WhatIfDeposit), home.Get(ProsperaSettings.WhatIfCosts));
}

/// <summary>A change to start a form from, filled in from the household's own accounts. Each figure is only a place to start.</summary>
internal static class ScenarioDefaults
{
    public static ScenarioChange For(ScenarioKind kind, ScenarioHousehold home, WhatIfStarts starts)
    {
        var from = home.NextMonth.ToProto();
        // These take some arranging.
        var later = home.NextMonth.AddMonths(3);
        var loan = home.Loans.FirstOrDefault(l => l.HasTerms) ?? home.Loans.FirstOrDefault(l => l.CanChange);
        var rated = loan ?? home.Savings.FirstOrDefault(a => a.CanChange);
        var item = home.Items.FirstOrDefault(i => !i.IsPay);
        var pay = home.Items.FirstOrDefault(i => i.IsPay);
        var everyday = home.Everyday?.Id ?? "";
        return kind.Slug switch
        {
            "rates" => new() { ShiftRates = new() { Scope = RateScope.Both, From = from, DeltaBp = starts.RateRiseBp } },
            "rate" => new() { SetRate = new() { AccountId = rated?.Id ?? "", From = from, RateBp = RateOf(rated, home.Today) ?? 0 } },
            "repayment" => new() { SetRepayment = new() { LoanId = loan?.Id ?? "", From = from, RepaymentCents = Faster(loan?.Repaid ?? 0) } },
            "interest-only" => new() { SetRepaymentType = new() { LoanId = loan?.Id ?? "", From = from, RepaymentType = RepaymentType.InterestOnly, InterestOnlyUntil = home.NextMonth.AddYears(2).ToProto() } },
            "refinance" => new()
            {
                Refinance = new() { LoanId = loan?.Id ?? "", On = from, RateBp = Math.Max(0, (RateOf(loan, home.Today) ?? starts.HomeRateBp) - 25), TermEnds = loan?.Terms?.Loan?.TermEnds ?? home.NextMonth.AddYears(30).ToProto(), CostsFromAccountId = everyday },
            },
            "one-off" => new() { OneOff = new() { On = from, FromAccountId = everyday } },
            "pay" => new() { ChangePay = new() { PayId = pay?.Id ?? "", From = from, GrossYearlyCents = Raised(pay?.Cents ?? 0) } },
            "leave" => new() { ChangePay = new() { PayId = pay?.Id ?? "", From = later.ToProto(), To = later.AddMonths(3).AddDays(-1).ToProto(), PercentBp = 0 } },
            "new-pay" => new() { AddPay = new() { PersonId = home.Names.People.FirstOrDefault()?.Id ?? "", AccountId = everyday, Frequency = Frequency.Fortnightly, First = from } },
            "spending" => new() { ChangeSpending = new() { From = from, PercentBp = 9_000 } },
            "new-item" => new() { AddFlow = new() { Kind = RecurringKind.Bill, AccountId = everyday, Frequency = Frequency.Monthly, First = from, Indexation = Indexation.Inflation } },
            "item" => new() { ChangeFlow = new() { FlowId = item?.Id ?? "", From = from, PercentBp = 11_000 } },
            "end-item" => new() { EndFlow = new() { FlowId = item?.Id ?? "", On = from } },
            "car" => new()
            {
                BuyCar = new()
                {
                    On = later.ToProto(), Name = "New car", DepositFromAccountId = everyday, RateBp = CarRate(home) ?? starts.CarRateBp, Months = starts.CarMonths, Frequency = Frequency.Monthly, PaidFromAccountId = everyday,
                    DepreciationBp = Math.Max(0, -home.Assumptions.VehicleGrowthBp),
                },
            },
            "property" => new() { BuyProperty = Property(home, later.ToProto(), everyday, starts) },
            _ => new() { SetAssumption = new() { Assumption = AssumptionKey.Inflation, ValueBp = home.Assumptions.InflationBp + 100 } },
        };
    }

    /// <summary>Whether a rate for a new loan is one the household has, or a guess.</summary>
    public static bool RateIsGuessed(ScenarioKind kind, ScenarioHousehold home) => kind.Slug switch { "car" => CarRate(home) is null, "property" => HomeRate(home) is null, _ => false };

    /// <summary>The rate an account has on a day; null when it has none.</summary>
    public static int? RateOf(ScenarioAccount? account, DateOnly day) => RateText.On(account?.Terms?.Loan?.Rates ?? account?.Terms?.Savings?.Rates ?? [], day)?.RateBp;

    private static int? CarRate(ScenarioHousehold home) => RateOf(home.Loans.FirstOrDefault(l => home.Names.Account(l.Id)?.Kind == AccountKind.CarLoan && l.HasTerms), home.Today);

    private static int? HomeRate(ScenarioHousehold home) => RateOf(home.Loans.FirstOrDefault(l => home.Names.Account(l.Id)?.Kind == AccountKind.Mortgage && l.HasTerms), home.Today);

    /// <summary>
    /// What the fullest cash account could buy with the deposit and the buying costs that a what-if starts with. A fifth down is what most lenders ask
    /// for without mortgage insurance, and a twentieth is about what buying costs.
    /// </summary>
    private static BuyPropertyChange Property(ScenarioHousehold home, Google.Type.Date on, string everyday, WhatIfStarts starts)
    {
        var most = home.Cash.FirstOrDefault();
        const long step = 10_000_00;
        var price = Math.Max(0, most?.BalanceCents ?? 0) * 100 / (starts.DepositPercent + starts.CostsPercent) / step * step;
        return new()
        {
            On = on, Name = "New property", PriceCents = price, DepositCents = price * starts.DepositPercent / 100, CostsCents = price * starts.CostsPercent / 100, DepositFromAccountId = most?.Id ?? "", RateBp = HomeRate(home) ?? starts.HomeRateBp, Years = 30,
            RepaymentType = RepaymentType.PrincipalAndInterest, PaidFromAccountId = everyday, GrowthBp = home.Assumptions.PropertyGrowthBp,
        };
    }

    /// <summary>A tenth more, up to the next $10.</summary>
    private static long Faster(long cents) => (cents * 11 / 10 + 999) / 1000 * 1000;

    /// <summary>A tenth more, to the nearest $1,000.</summary>
    private static long Raised(long cents) => (cents * 11 / 10 + 50_000) / 100_000 * 100_000;
}
