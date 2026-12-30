using System.ComponentModel;
using System.Text.Json.Serialization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Date = Google.Type.Date;

namespace Prospera.Server.Mcp;

/// <summary>The kinds of change an assistant can try. Changing or adding a pay, wage growth and taxed income aren't among them, and the API refuses them too.</summary>
internal enum WhatIfKind
{
    OneOff, NewBill, NewIncome, NewTransfer, ChangeBillOrIncome, StopBillOrIncome, ChangeSpending, SetRate, MoveRates, SetRepayment, InterestOnly, PayPrincipalToo, Refinance, BuyCar, BuyHome, BuyInvestmentProperty,
    SetInflation, SetPropertyGrowth, SetSharesGrowth, SetSuperGrowth, SetVehicleGrowth,
}

internal enum HowOften { Once, Weekly, Fortnightly, FourWeekly, Monthly, Quarterly, HalfYearly, Yearly }

internal enum WhoseRates { VariableLoans, Savings, Both }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record WhatIfOwner([property: JsonPropertyName("person_id"), Description("The person's id from get_overview.")] string PersonId, [property: JsonPropertyName("share_bp"), Description("Their share in hundredths of a percent: 5000 is half. The shares add up to 10000.")] int ShareBp);

/// <summary>One change to try, as an assistant writes it. Its fields say their own names, since Foyer's server reads them its own way. The API checks it as it does a saved one.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record WhatIfChange
{
    [Description("""
        What changes, and what else to give with it:
        one_off: name, from (the day), amount_cents, from_account_id and/or to_account_id.
        new_bill, new_income (after tax): name, amount_cents, how_often, from, account_id; until if it ends.
        new_transfer: the same, with to_account_id.
        change_bill_or_income: item_id, from, and amount_cents or percent_bp.
        stop_bill_or_income: item_id, from.
        change_spending: from, and amount_cents (a week) or percent_bp; envelope_id for one envelope, without it all spending by percent_bp; until if it ends.
        set_rate: account_id of a loan or savings account, from, rate_bp.
        move_rates: whose_rates, from, rate_bp (how far, negative for down).
        set_repayment: account_id of a loan, from, amount_cents, how_often if that changes.
        interest_only: account_id of a loan, from; until if it ends. pay_principal_too: account_id of a loan, from.
        refinance: account_id of a loan, from, rate_bp, until (when the loan must be cleared), costs_cents, from_account_id for the costs.
        buy_car: name, from, price_cents, deposit_cents, from_account_id for the deposit, account_id that repays the loan, rate_bp, months, how_often, growth_bp (negative: what it loses a year), owners.
        buy_home, buy_investment_property: name, from, price_cents, deposit_cents, costs_cents (stamp duty included), from_account_id, account_id that repays the loan, rate_bp, months (whole years), growth_bp, yearly_costs_cents, owners; weekly_rent_cents for an investment.
        set_inflation, set_property_growth, set_shares_growth, set_super_growth, set_vehicle_growth: rate_bp.
        """)]
    [JsonPropertyName("kind")] [JsonConverter(typeof(Choices<WhatIfKind>))] public required WhatIfKind Kind { get; init; }
    [JsonPropertyName("name")] [Description("What to call it.")] public string Name { get; init; } = "";
    [JsonPropertyName("from")] [Description("The first day of it, or the day it happens: YYYY-MM-DD, not before today.")] public string From { get; init; } = "";
    [JsonPropertyName("until")] [Description("The last day of it, YYYY-MM-DD.")] public string Until { get; init; } = "";
    [JsonPropertyName("amount_cents")] [Description("How much, in whole cents and never negative.")] public long? AmountCents { get; init; }
    [JsonPropertyName("percent_bp")] [Description("The new amount as a part of the old, in hundredths of a percent: 9000 is a tenth less, 11000 a tenth more.")] public int? PercentBp { get; init; }
    [JsonPropertyName("rate_bp")] [Description("A yearly rate in hundredths of a percent: 6.25% is 625.")] public int? RateBp { get; init; }
    [JsonPropertyName("how_often")] [JsonConverter(typeof(Choices<HowOften>))] public HowOften? HowOften { get; init; }
    [JsonPropertyName("whose_rates")] [JsonConverter(typeof(Choices<WhoseRates>))] public WhoseRates? WhoseRates { get; init; }
    [JsonPropertyName("account_id")] [Description("An account's id from list_accounts.")] public string AccountId { get; init; } = "";
    [JsonPropertyName("from_account_id")] [Description("The id of the account money comes from.")] public string FromAccountId { get; init; } = "";
    [JsonPropertyName("to_account_id")] [Description("The id of the account money goes to.")] public string ToAccountId { get; init; } = "";
    [JsonPropertyName("item_id")] [Description("A bill's, income's or transfer's item_id from list_bills.")] public string ItemId { get; init; } = "";
    [JsonPropertyName("envelope_id")] [Description("An envelope's id from get_budget.")] public string EnvelopeId { get; init; } = "";
    [JsonPropertyName("price_cents")] public long? PriceCents { get; init; }
    [JsonPropertyName("deposit_cents")] public long? DepositCents { get; init; }
    [JsonPropertyName("costs_cents")] public long? CostsCents { get; init; }
    [JsonPropertyName("yearly_costs_cents")] [Description("What owning it costs a year, such as rates and insurance.")] public long? YearlyCostsCents { get; init; }
    [JsonPropertyName("weekly_rent_cents")] public long? WeeklyRentCents { get; init; }
    [JsonPropertyName("months")] [Description("The loan's term in months.")] public int? Months { get; init; }
    [JsonPropertyName("growth_bp")] [Description("What it gains in value a year in hundredths of a percent, negative for a loss.")] public int? GrowthBp { get; init; }
    [JsonPropertyName("owners")] [Description("Who owns it.")] public IReadOnlyList<WhatIfOwner>? Owners { get; init; }

    /// <summary>The same as the API takes it. What is missing is left out, and the API says what it needs.</summary>
    /// <param name="at">Which one it is, for what is said about it.</param>
    public ScenarioChange ToChange(string at)
    {
        var (from, until) = (Day("from", From), Day("until", Until));
        var often = HowOften is { } h ? Enum.Parse<Frequency>(h.ToString()) : Frequency.Unspecified;
        return Kind switch
        {
            WhatIfKind.OneOff => new() { OneOff = new() { Name = Name, On = from, AmountCents = AmountCents ?? 0, FromAccountId = FromAccountId, ToAccountId = ToAccountId } },
            WhatIfKind.NewBill => Flow(RecurringKind.Bill),
            WhatIfKind.NewIncome => Flow(RecurringKind.Income),
            WhatIfKind.NewTransfer => Flow(RecurringKind.Transfer),
            WhatIfKind.ChangeBillOrIncome => new() { ChangeFlow = Altered(new() { FlowId = ItemId, From = from }) },
            WhatIfKind.StopBillOrIncome => new() { EndFlow = new() { FlowId = ItemId, On = from } },
            WhatIfKind.ChangeSpending => new() { ChangeSpending = Spent(new() { SpendingId = EnvelopeId, From = from, To = until }) },
            WhatIfKind.SetRate => new() { SetRate = new() { AccountId = AccountId, From = from, RateBp = Rate() } },
            WhatIfKind.MoveRates => new() { ShiftRates = new() { Scope = WhoseRates is { } w ? Enum.Parse<RateScope>(w.ToString()) : RateScope.Unspecified, From = from, DeltaBp = Rate() } },
            WhatIfKind.SetRepayment => new() { SetRepayment = new() { LoanId = AccountId, From = from, RepaymentCents = Given("amount_cents", AmountCents), Frequency = often } },
            WhatIfKind.InterestOnly => new() { SetRepaymentType = new() { LoanId = AccountId, From = from, RepaymentType = RepaymentType.InterestOnly, InterestOnlyUntil = until } },
            WhatIfKind.PayPrincipalToo => new() { SetRepaymentType = new() { LoanId = AccountId, From = from, RepaymentType = RepaymentType.PrincipalAndInterest } },
            WhatIfKind.Refinance => new() { Refinance = new() { LoanId = AccountId, On = from, RateBp = Rate(), TermEnds = until, CostsCents = CostsCents ?? 0, CostsFromAccountId = FromAccountId } },
            WhatIfKind.BuyCar => new()
            {
                BuyCar = new()
                {
                    Name = Name, On = from, PriceCents = PriceCents ?? 0, DepositCents = DepositCents ?? 0, DepositFromAccountId = FromAccountId, PaidFromAccountId = AccountId, RateBp = Rate(),
                    Months = Months ?? 0, Frequency = often, DepreciationBp = -Given("growth_bp", GrowthBp), Owners = { Owned() },
                },
            },
            WhatIfKind.BuyHome => Property(false),
            WhatIfKind.BuyInvestmentProperty => Property(true),
            WhatIfKind.SetInflation => Assume(AssumptionKey.Inflation),
            WhatIfKind.SetPropertyGrowth => Assume(AssumptionKey.PropertyGrowth),
            WhatIfKind.SetSharesGrowth => Assume(AssumptionKey.SharesGrowth),
            WhatIfKind.SetSuperGrowth => Assume(AssumptionKey.SuperGrowth),
            WhatIfKind.SetVehicleGrowth => Assume(AssumptionKey.VehicleGrowth),
            _ => throw new AssistantRefusal($"{at}: this kind of change is not known."),
        };

        ScenarioChange Flow(RecurringKind kind) => new()
        {
            AddFlow = new() { Name = Name, Kind = kind, AccountId = AccountId, ToAccountId = kind == RecurringKind.Transfer ? ToAccountId : "", AmountCents = AmountCents ?? 0, Frequency = often, First = from, Last = until },
        };

        ScenarioChange Assume(AssumptionKey key) => new() { SetAssumption = new() { Assumption = key, ValueBp = Rate() } };

        ScenarioChange Property(bool let)
        {
            var months = Months ?? 0;
            if (months % 12 != 0) throw new AssistantRefusal($"{at}.months: give whole years, such as 360.");
            return new()
            {
                BuyProperty = new()
                {
                    Name = Name, On = from, PriceCents = PriceCents ?? 0, DepositCents = DepositCents ?? 0, CostsCents = CostsCents ?? 0, DepositFromAccountId = FromAccountId, PaidFromAccountId = AccountId,
                    RateBp = Rate(), Years = months / 12, RepaymentType = RepaymentType.PrincipalAndInterest, GrowthBp = Given("growth_bp", GrowthBp), YearlyCostsCents = YearlyCostsCents ?? 0,
                    Investment = let, WeeklyRentCents = WeeklyRentCents ?? 0, Owners = { Owned() },
                },
            };
        }

        ChangeFlowChange Altered(ChangeFlowChange change)
        {
            if (AmountCents is { } cents) change.AmountCents = cents;
            if (PercentBp is { } percent) change.PercentBp = percent;
            return change;
        }

        ChangeSpendingChange Spent(ChangeSpendingChange change)
        {
            if (AmountCents is { } cents) change.WeeklyCents = cents;
            if (PercentBp is { } percent) change.PercentBp = percent;
            return change;
        }

        IEnumerable<AccountOwner> Owned() => (Owners ?? []).Select(o => new AccountOwner { PersonId = o.PersonId, BasisPoints = o.ShareBp });
        Date? Day(string field, string value) => value.Length == 0 ? null : Said.ReadDay($"{at}.{field}", value).ToProto();
        int Rate() => Given("rate_bp", RateBp);

        // Zero would be a figure nobody gave.
        T Given<T>(string field, T? value) where T : struct => value ?? throw new AssistantRefusal($"{at}.{field}: this is needed.");
    }
}
