using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using AssumptionKey = Prospera.Contracts.V1.AssumptionKey;
using EngineChange = Prospera.Forecasting.Change;
using Frequency = Prospera.Forecasting.Frequency;
using Indexation = Prospera.Contracts.V1.Indexation;
using RateScope = Prospera.Contracts.V1.RateScope;
using RepaymentType = Prospera.Contracts.V1.RepaymentType;

namespace Prospera.Server.Forecasts;

/// <summary>A scenario's change between the contract, the database, the engine and the change record.</summary>
internal static class ChangeMapper
{
    private const int MaxBp = AccountRateStepEntity.MaxBp;
    private const int WholeBp = 10_000;

    // Reading what was asked for.

    /// <summary>
    /// Sets a change to what was asked for, noting what is wrong with it field by field.
    /// </summary>
    /// <param name="plan">What the change would work on: whatever it names must be there.</param>
    public static void Read(Fields read, ScenarioChange asked, ScenarioChangeEntity change, Plan plan)
    {
        var kind = KindOf(asked);
        if (kind is null) read.Wrong("change", "Choose what to change.");
        else if (change.Kind != kind) read.Wrong("change", "A change can't become another kind. Remove it and add a new one.");
        else Set();

        void Set()
        {
            switch (asked.ChangeCase)
            {
                case ScenarioChange.ChangeOneofCase.SetRate:
                    var rate = asked.SetRate;
                    Subject("account_id", rate.AccountId, Accounts(a => a.Terms is Forecasting.LoanTerms or Forecasting.SavingsTerms), "Choose a loan or savings account that has its terms entered.");
                    (change.From, change.RateBp) = (Day("from", rate.From), Rate("rate_bp", rate.RateBp));
                    break;
                case ScenarioChange.ChangeOneofCase.ShiftRates:
                    var shift = asked.ShiftRates;
                    change.Scope = Known("scope", shift.Scope, "Choose whose rates move.");
                    (change.From, change.DeltaBp) = (Day("from", shift.From), Growth("delta_bp", shift.DeltaBp));
                    if (shift.DeltaBp == 0) read.Wrong("delta_bp", "Enter how far rates move.");
                    break;
                case ScenarioChange.ChangeOneofCase.SetRepayment:
                    var repayment = asked.SetRepayment;
                    Loan(repayment.LoanId);
                    (change.From, change.AmountCents) = (Day("from", repayment.From), Cents("repayment_cents", repayment.RepaymentCents));
                    change.Frequency = repayment.Frequency == default ? null : Often(repayment.Frequency, once: false);
                    break;
                case ScenarioChange.ChangeOneofCase.SetRepaymentType:
                    var type = asked.SetRepaymentType;
                    Loan(type.LoanId);
                    (change.From, change.RepaymentType) = (Day("from", type.From), Known("repayment_type", type.RepaymentType, "Choose what is repaid."));
                    change.InterestOnlyUntil = type.RepaymentType == RepaymentType.InterestOnly ? read.Day("interest_only_until", type.InterestOnlyUntil) : null;
                    if (change.InterestOnlyUntil < change.From) read.Wrong("interest_only_until", "This is before it starts.");
                    break;
                case ScenarioChange.ChangeOneofCase.Refinance:
                    var refinance = asked.Refinance;
                    Loan(refinance.LoanId);
                    (change.From, change.RateBp, change.TermEnds) = (Day("on", refinance.On), Rate("rate_bp", refinance.RateBp), Day("term_ends", refinance.TermEnds));
                    if (change.TermEnds <= change.From) read.Wrong("term_ends", "The new term must end after it starts.");
                    change.CostsCents = Cents("costs_cents", refinance.CostsCents);
                    change.FromAccountId = Cash("costs_from_account_id", refinance.CostsFromAccountId, needed: refinance.CostsCents > 0);
                    break;
                case ScenarioChange.ChangeOneofCase.OneOff:
                    var once = asked.OneOff;
                    (change.Name, change.From, change.AmountCents) = (Name(once.Name), Day("on", once.On), Amount("amount_cents", once.AmountCents));
                    (change.FromAccountId, change.ToAccountId) = (Account("from_account_id", once.FromAccountId, false), Account("to_account_id", once.ToAccountId, false));
                    if (once.FromAccountId.Length + once.ToAccountId.Length == 0) read.Wrong("from_account_id", "Choose an account it comes from or goes to.");
                    else if (change.FromAccountId is not null && change.FromAccountId == change.ToAccountId) read.Wrong("to_account_id", "Choose two different accounts.");
                    break;
                case ScenarioChange.ChangeOneofCase.AddFlow:
                    var flow = asked.AddFlow;
                    (change.Name, change.FlowKind) = (Name(flow.Name), Known("kind", flow.Kind, "Choose income, a bill or a transfer."));
                    var income = flow.Kind == RecurringKind.Income;
                    var account = Account("account_id", flow.AccountId, true);
                    var other = flow.Kind == RecurringKind.Transfer ? Account("to_account_id", flow.ToAccountId, true) : null;
                    if (account is not null && account == other) read.Wrong("to_account_id", "Choose two different accounts.");
                    (change.FromAccountId, change.ToAccountId) = income ? (null, account) : (account, other);
                    (change.AmountCents, change.Frequency) = (Amount("amount_cents", flow.AmountCents), Often(flow.Frequency, once: true));
                    Period("first", flow.First, "last", flow.Last);
                    change.Indexation = flow.Indexation == default ? Indexation.None : Known("indexation", flow.Indexation, "Choose how it rises.");
                    change.OwnRateBp = flow.Indexation == Indexation.Own ? Growth("own_rate_bp", flow.OwnRateBp) : null;
                    change.Taxable = income && flow.Taxable;
                    break;
                case ScenarioChange.ChangeOneofCase.ChangeFlow:
                    var altered = asked.ChangeFlow;
                    Subject("flow_id", altered.FlowId, Flows(), "Choose income, a bill or a transfer.");
                    change.From = Day("from", altered.From);
                    NewAmount("amount_cents", altered.HasAmountCents ? altered.AmountCents : null, altered.HasPercentBp ? altered.PercentBp : null);
                    break;
                case ScenarioChange.ChangeOneofCase.EndFlow:
                    Subject("flow_id", asked.EndFlow.FlowId, Flows(), "Choose income, a bill or a transfer.");
                    change.From = Day("on", asked.EndFlow.On);
                    break;
                case ScenarioChange.ChangeOneofCase.ChangeSpending:
                    var spending = asked.ChangeSpending;
                    if (spending.SpendingId.Length == 0) (change.SubjectId, change.SubjectName) = (null, null);
                    else Subject("spending_id", spending.SpendingId, plan.Spending.Select(s => (s.Id, s.Name)), "Choose one of the forecast's kinds of spending.");
                    Period("from", spending.From, "to", spending.To);
                    NewAmount("weekly_cents", spending.HasWeeklyCents ? spending.WeeklyCents : null, spending.HasPercentBp ? spending.PercentBp : null);
                    if (spending.SpendingId.Length == 0 && spending.HasWeeklyCents) read.Wrong("weekly_cents", "All spending can only change by a percentage.");
                    break;
                case ScenarioChange.ChangeOneofCase.ChangePay:
                    var pay = asked.ChangePay;
                    Subject("pay_id", pay.PayId, plan.Pays.Select(p => (p.Id, p.Name)), "Choose a pay that has its details entered.");
                    Period("from", pay.From, "to", pay.To);
                    change.GrossYearlyCents = pay.HasGrossYearlyCents ? Amount("gross_yearly_cents", pay.GrossYearlyCents) : null;
                    change.PercentBp = pay.HasPercentBp ? Percent(pay.PercentBp) : null;
                    if (!pay.HasGrossYearlyCents && !pay.HasPercentBp) read.Wrong("gross_yearly_cents", "Enter the new pay or a percentage.");
                    break;
                case ScenarioChange.ChangeOneofCase.AddPay:
                    var added = asked.AddPay;
                    change.Name = Name(added.Name);
                    change.PersonId = read.Id("person_id", added.PersonId);
                    if (change.PersonId is { } earner && plan.People.All(p => p.Id != earner)) read.Wrong("person_id", "Choose someone in the household.");
                    (change.ToAccountId, change.Frequency) = (Cash("account_id", added.AccountId, needed: true), Often(added.Frequency, once: true));
                    Period("first", added.First, "last", added.Last);
                    (change.GrossYearlyCents, change.SacrificePerPayCents) = (Amount("gross_yearly_cents", added.GrossYearlyCents), Cents("sacrifice_per_pay_cents", added.SacrificePerPayCents));
                    change.NetPerPayCents = added.HasNetPerPayCents ? Cents("net_per_pay_cents", added.NetPerPayCents) : null;
                    change.SuperAccountId = Of("super_account_id", added.SuperAccountId, a => a.Type == AccountType.Super, "Choose a super account.");
                    if (change.Frequency is { } often && change.NetPerPayCents + change.SacrificePerPayCents > PayMaths.GrossPerPay(change.GrossYearlyCents ?? 0, new Schedule(often, default).PerYear))
                        read.Wrong("net_per_pay_cents", "This and what goes to super are more than the pay before tax.");
                    break;
                case ScenarioChange.ChangeOneofCase.BuyCar:
                    var car = asked.BuyCar;
                    Bought(car.Name, car.On, car.PriceCents, car.DepositCents, 0, car.DepositFromAccountId, car.PaidFromAccountId, false, car.RateBp, car.Owners);
                    change.Months = Between("months", car.Months, 1, 360, "Enter the loan's term in months, up to 360.");
                    change.Frequency = Often(car.Frequency, once: false);
                    change.GrowthBp = -Rate("depreciation_bp", car.DepreciationBp);
                    break;
                case ScenarioChange.ChangeOneofCase.BuyProperty:
                    var home = asked.BuyProperty;
                    Bought(home.Name, home.On, home.PriceCents, home.DepositCents, home.CostsCents, home.DepositFromAccountId, home.PaidFromAccountId,
                        home.YearlyCostsCents > 0 || (home.Investment && home.WeeklyRentCents > 0), home.RateBp, home.Owners);
                    change.CostsCents = Cents("costs_cents", home.CostsCents);
                    change.Years = Between("years", home.Years, 1, 50, "Enter the loan's term in years, up to 50.");
                    change.RepaymentType = Known("repayment_type", home.RepaymentType, "Choose what is repaid.");
                    change.InterestOnlyYears = home.RepaymentType == RepaymentType.InterestOnly
                        ? Between("interest_only_years", home.InterestOnlyYears, 0, Math.Max(0, home.Years - 1), "Interest only must end before the loan does.") : 0;
                    (change.GrowthBp, change.YearlyCostsCents, change.Investment) = (Growth("growth_bp", home.GrowthBp), Cents("yearly_costs_cents", home.YearlyCostsCents), home.Investment);
                    change.WeeklyRentCents = home.Investment ? Cents("weekly_rent_cents", home.WeeklyRentCents) : 0;
                    change.CapitalWorksYearlyCents = home.Investment ? Cents("capital_works_yearly_cents", home.CapitalWorksYearlyCents) : 0;
                    change.NewBuild = home.Investment && home.NewBuild;
                    break;
                case ScenarioChange.ChangeOneofCase.SetAssumption:
                    var assumption = asked.SetAssumption;
                    change.Assumption = Known("assumption", assumption.Assumption, "Choose an assumption.");
                    change.ValueBp = assumption.Assumption is AssumptionKey.Inflation or AssumptionKey.WageGrowth ? Rate("value_bp", assumption.ValueBp) : Growth("value_bp", assumption.ValueBp);
                    break;
            }
        }

        // What it names.

        IEnumerable<(Guid, string)> Accounts(Func<PlanAccount, bool> which) => plan.Accounts.Where(which).Select(a => (a.Id, a.Name));
        IEnumerable<(Guid, string)> Flows() => plan.Flows.Select(f => (f.Id, f.Name));
        void Loan(string id) => Subject("loan_id", id, Accounts(a => a.Terms is Forecasting.LoanTerms), "Choose a loan that has its terms entered.");

        void Subject(string field, string id, IEnumerable<(Guid Id, string Name)> all, string missing)
        {
            change.SubjectId = read.Id(field, id);
            if (change.SubjectId is not { } given) return;
            change.SubjectName = all.Where(s => s.Id == given).Select(s => s.Name).FirstOrDefault();
            if (change.SubjectName is null) read.Wrong(field, missing);
        }

        Guid? Of(string field, string id, Func<PlanAccount, bool> which, string missing)
        {
            var given = read.OptionalId(field, id);
            if (given is not null && !plan.Accounts.Any(a => a.Id == given && which(a))) read.Wrong(field, missing);
            return given;
        }

        Guid? Account(string field, string id, bool needed)
        {
            if (needed && id.Length == 0) read.Wrong(field, "Choose an account.");
            return Of(field, id, _ => true, "Choose an open account.");
        }

        Guid? Cash(string field, string id, bool needed)
        {
            if (needed && id.Length == 0) read.Wrong(field, "Choose an account.");
            return Of(field, id, a => a.Type is AccountType.Cash or AccountType.Offset or AccountType.Savings, "Choose an open transaction, savings or offset account.");
        }

        void Bought(string name, Google.Type.Date? on, long price, long deposit, long costs, string depositFrom, string paidFrom, bool runs, int rate, IReadOnlyList<AccountOwner> owners)
        {
            (change.Name, change.From, change.PriceCents, change.DepositCents) = (Name(name), Day("on", on), Amount("price_cents", price), Cents("deposit_cents", deposit));
            if (deposit > price) read.Wrong("deposit_cents", "This is more than the price.");
            change.FromAccountId = Cash("deposit_from_account_id", depositFrom, needed: deposit > 0 || costs > 0);
            change.PaidFromAccountId = Cash("paid_from_account_id", paidFrom, needed: deposit < price || runs);
            change.RateBp = Rate("rate_bp", rate);
            var shares = owners.Select(o => (Id: Guid.TryParse(o.PersonId, out var id) ? id : Guid.Empty, o.BasisPoints)).ToList();
            if (shares.Count == 0) read.Wrong("owners", "Choose at least one owner.");
            else if (shares.Any(o => plan.People.All(p => p.Id != o.Id))) read.Wrong("owners", "One of these people doesn't exist.");
            else if (shares.DistinctBy(o => o.Id).Count() != shares.Count) read.Wrong("owners", "Choose each owner once.");
            else if (shares.Any(o => o.BasisPoints is < 1 or > WholeBp) || shares.Sum(o => (long)o.BasisPoints) != WholeBp) read.Wrong("owners", "The owners' shares must each be more than zero and total 100%.");
            else
            {
                change.Owners.RemoveAll(o => shares.All(s => s.Id != o.PersonId));
                foreach (var (id, share) in shares)
                {
                    if (change.Owners.Find(o => o.PersonId == id) is { } owner) owner.BasisPoints = share;
                    else change.Owners.Add(new() { ChangeId = change.Id, PersonId = id, BasisPoints = share });
                }
            }
        }

        // Its figures.

        string Name(string name) => read.Line("name", name, RecurringItemEntity.NameMax, "Enter a name.");
        DateOnly? Day(string field, Google.Type.Date? day) => read.Day(field, day, "Enter a date.");

        void Period(string firstField, Google.Type.Date? first, string lastField, Google.Type.Date? last)
        {
            (change.From, change.To) = (Day(firstField, first), read.Day(lastField, last));
            if (change.To < change.From) read.Wrong(lastField, "This is before the first date.");
        }

        void NewAmount(string field, long? cents, int? percent)
        {
            if (cents is null == percent is null) read.Wrong(field, "Enter an amount or a percentage, not both.");
            (change.AmountCents, change.PercentBp) = (cents is { } c ? Cents(field, c) : null, percent is { } p ? Percent(p) : null);
        }

        long Cents(string field, long cents)
        {
            if (cents < 0) read.Wrong(field, "This can't be less than zero.");
            return read.Cents(field, cents);
        }

        long Amount(string field, long cents)
        {
            if (cents <= 0) read.Wrong(field, "Enter an amount more than zero.");
            return read.Cents(field, cents);
        }

        int Between(string field, int value, int least, int most, string message)
        {
            if (value < least || value > most) read.Wrong(field, message);
            return value;
        }

        int Rate(string field, int bp) => Between(field, bp, 0, MaxBp, "Enter a rate from 0% to 50%.");
        int Growth(string field, int bp) => Between(field, bp, -MaxBp, MaxBp, "Enter a rate from -50% to 50%.");
        int Percent(int bp) => Between("percent_bp", bp, 0, 10 * WholeBp, "Enter a percentage from 0% to 1000%.");

        Frequency? Often(Contracts.V1.Frequency frequency, bool once)
        {
            var often = Frequencies.FromProto(frequency);
            if (often is null || (often == Frequency.Once && !once)) read.Wrong("frequency", "Choose how often.");
            return often;
        }

        T Known<T>(string field, T value, string missing) where T : struct, Enum
        {
            if (!Enum.IsDefined(value) || EqualityComparer<T>.Default.Equals(value, default)) read.Wrong(field, missing);
            return value;
        }
    }

    /// <summary>What kind of change was asked for; null for none.</summary>
    public static ChangeKind? KindOf(ScenarioChange? asked) => Enum.TryParse<ChangeKind>(asked?.ChangeCase.ToString(), out var kind) ? kind : null;

    /// <summary>
    /// Whether what the forecast makes of a change gives away what someone earns before tax, or the rate they are taxed at: a pay
    /// that rises by 1% rises by a hundredth of itself. An assistant isn't shown that.
    /// </summary>
    public static bool TellsPay(ScenarioChangeEntity change) =>
        change.Kind is ChangeKind.ChangePay or ChangeKind.AddPay || change.Assumption == AssumptionKey.WageGrowth || change.Taxable == true;

    // What the contract shows.

    public static ScenarioChange ToMessage(ScenarioChangeEntity c, PlanNames names)
    {
        var message = new ScenarioChange { Id = c.Id.ToString(), Summary = Summary(c, names), Version = c.Version };
        var (subject, from, to) = ($"{c.SubjectId}", c.From.ToProto(), c.To.ToProto());
        var frequency = c.Frequency?.ToProto() ?? default;
        switch (c.Kind)
        {
            case ChangeKind.SetRate:
                message.SetRate = new() { AccountId = subject, From = from, RateBp = c.RateBp!.Value };
                break;
            case ChangeKind.ShiftRates:
                message.ShiftRates = new() { Scope = c.Scope!.Value, From = from, DeltaBp = c.DeltaBp!.Value };
                break;
            case ChangeKind.SetRepayment:
                message.SetRepayment = new() { LoanId = subject, From = from, RepaymentCents = c.AmountCents!.Value, Frequency = frequency };
                break;
            case ChangeKind.SetRepaymentType:
                message.SetRepaymentType = new() { LoanId = subject, From = from, RepaymentType = c.RepaymentType!.Value, InterestOnlyUntil = c.InterestOnlyUntil.ToProto() };
                break;
            case ChangeKind.Refinance:
                message.Refinance = new() { LoanId = subject, On = from, RateBp = c.RateBp!.Value, TermEnds = c.TermEnds.ToProto(), CostsCents = c.CostsCents!.Value, CostsFromAccountId = $"{c.FromAccountId}" };
                break;
            case ChangeKind.OneOff:
                message.OneOff = new() { On = from, FromAccountId = $"{c.FromAccountId}", ToAccountId = $"{c.ToAccountId}", AmountCents = c.AmountCents!.Value, Name = c.Name };
                break;
            case ChangeKind.AddFlow:
                var income = c.FlowKind == RecurringKind.Income;
                message.AddFlow = new()
                {
                    Name = c.Name, Kind = c.FlowKind!.Value, AccountId = $"{(income ? c.ToAccountId : c.FromAccountId)}", ToAccountId = income ? "" : $"{c.ToAccountId}", AmountCents = c.AmountCents!.Value,
                    Frequency = frequency, First = from, Last = to, Indexation = c.Indexation!.Value, OwnRateBp = c.OwnRateBp ?? 0, Taxable = c.Taxable!.Value,
                };
                break;
            case ChangeKind.ChangeFlow:
                message.ChangeFlow = new() { FlowId = subject, From = from };
                if (c.AmountCents is { } amount) message.ChangeFlow.AmountCents = amount;
                if (c.PercentBp is { } part) message.ChangeFlow.PercentBp = part;
                break;
            case ChangeKind.EndFlow:
                message.EndFlow = new() { FlowId = subject, On = from };
                break;
            case ChangeKind.ChangeSpending:
                message.ChangeSpending = new() { SpendingId = subject, From = from, To = to };
                if (c.AmountCents is { } weekly) message.ChangeSpending.WeeklyCents = weekly;
                if (c.PercentBp is { } of) message.ChangeSpending.PercentBp = of;
                break;
            case ChangeKind.ChangePay:
                message.ChangePay = new() { PayId = subject, From = from, To = to };
                if (c.GrossYearlyCents is { } gross) message.ChangePay.GrossYearlyCents = gross;
                if (c.PercentBp is { } worked) message.ChangePay.PercentBp = worked;
                break;
            case ChangeKind.AddPay:
                message.AddPay = new()
                {
                    Name = c.Name, PersonId = $"{c.PersonId}", AccountId = $"{c.ToAccountId}", GrossYearlyCents = c.GrossYearlyCents!.Value, Frequency = frequency, First = from, Last = to,
                    SacrificePerPayCents = c.SacrificePerPayCents!.Value, SuperAccountId = $"{c.SuperAccountId}",
                };
                if (c.NetPerPayCents is { } net) message.AddPay.NetPerPayCents = net;
                break;
            case ChangeKind.BuyCar:
                message.BuyCar = new()
                {
                    On = from, Name = c.Name, PriceCents = c.PriceCents!.Value, DepositCents = c.DepositCents!.Value, DepositFromAccountId = $"{c.FromAccountId}", RateBp = c.RateBp!.Value,
                    Months = c.Months!.Value, Frequency = frequency, PaidFromAccountId = $"{c.PaidFromAccountId}", DepreciationBp = -c.GrowthBp!.Value, Owners = { Owners() },
                };
                break;
            case ChangeKind.BuyProperty:
                message.BuyProperty = new()
                {
                    On = from, Name = c.Name, PriceCents = c.PriceCents!.Value, DepositCents = c.DepositCents!.Value, DepositFromAccountId = $"{c.FromAccountId}", CostsCents = c.CostsCents!.Value,
                    RateBp = c.RateBp!.Value, Years = c.Years!.Value, RepaymentType = c.RepaymentType!.Value, InterestOnlyYears = c.InterestOnlyYears!.Value, PaidFromAccountId = $"{c.PaidFromAccountId}",
                    Owners = { Owners() }, GrowthBp = c.GrowthBp!.Value, YearlyCostsCents = c.YearlyCostsCents!.Value, Investment = c.Investment!.Value, WeeklyRentCents = c.WeeklyRentCents!.Value,
                    CapitalWorksYearlyCents = c.CapitalWorksYearlyCents!.Value, NewBuild = c.NewBuild!.Value,
                };
                break;
            case ChangeKind.SetAssumption:
                message.SetAssumption = new() { Assumption = c.Assumption!.Value, ValueBp = c.ValueBp!.Value };
                break;
        }

        return message;

        IEnumerable<AccountOwner> Owners() => c.Owners.OrderByDescending(o => o.BasisPoints).ThenBy(o => o.PersonId).Select(o => new AccountOwner { PersonId = o.PersonId.ToString(), BasisPoints = o.BasisPoints });
    }

    /// <summary>What a change does, in a few words. Something it names is called what it is now, or what it was when it has gone.</summary>
    public static string Summary(ScenarioChangeEntity c, PlanNames names)
    {
        var subject = names.Subject(c);
        return c.Kind switch
        {
            ChangeKind.SetRate => $"Set the rate of {subject}",
            ChangeKind.ShiftRates => (c.DeltaBp > 0 ? "Raise " : "Cut ") + c.Scope switch
            {
                RateScope.VariableLoans => "variable loan rates",
                RateScope.Savings => "savings rates",
                _ => "loan and savings rates",
            },
            ChangeKind.SetRepayment => $"Set the repayment of {subject}",
            ChangeKind.SetRepaymentType => $"Make {subject} {(c.RepaymentType == RepaymentType.InterestOnly ? "interest only" : "repay principal and interest")}",
            ChangeKind.Refinance => $"Refinance {subject}",
            ChangeKind.OneOff => $"One-off: {c.Name}",
            ChangeKind.AddFlow or ChangeKind.AddPay => $"Add {c.Name}",
            ChangeKind.ChangeFlow or ChangeKind.ChangePay => $"Change {subject}",
            ChangeKind.EndFlow => $"End {subject}",
            ChangeKind.ChangeSpending => $"Change {subject ?? "all spending"}",
            ChangeKind.BuyCar or ChangeKind.BuyProperty => $"Buy {c.Name}",
            _ => $"Assume another {Words(c.Assumption)}",
        };
    }

    private static string Words(AssumptionKey? key) => key switch
    {
        AssumptionKey.Inflation => "inflation",
        AssumptionKey.WageGrowth => "wage growth",
        AssumptionKey.PropertyGrowth => "property growth",
        AssumptionKey.SharesGrowth => "growth of shares",
        AssumptionKey.SuperGrowth => "growth of super",
        _ => "loss in value of vehicles",
    };

    // What the engine is given.

    public static EngineChange ToEngine(ScenarioChangeEntity c, IReadOnlyDictionary<Guid, int> order)
    {
        var (id, from) = (c.Id, c.From ?? default);
        var subject = c.SubjectId ?? Guid.Empty;
        return c.Kind switch
        {
            ChangeKind.SetRate => new SetRate(id, subject, from, c.RateBp!.Value),
            ChangeKind.ShiftRates => new ShiftRates(id, Same<Prospera.Forecasting.RateScope>(c.Scope), from, c.DeltaBp!.Value),
            ChangeKind.SetRepayment => new SetRepayment(id, subject, from, c.AmountCents!.Value, c.Frequency),
            ChangeKind.SetRepaymentType => new SetRepaymentType(id, subject, from, Same<Prospera.Forecasting.RepaymentType>(c.RepaymentType), c.InterestOnlyUntil),
            ChangeKind.Refinance => new Refinance(id, subject, from, c.RateBp!.Value, c.TermEnds!.Value, c.CostsCents!.Value, c.FromAccountId ?? Guid.Empty),
            ChangeKind.OneOff => new OneOff(id, from, c.FromAccountId, c.ToAccountId, c.AmountCents!.Value, c.Name!),
            ChangeKind.AddFlow => new AddFlow(id, new(id, c.Name!, Same<FlowKind>(c.FlowKind), (c.FlowKind == RecurringKind.Income ? c.ToAccountId : c.FromAccountId)!.Value,
                c.FlowKind == RecurringKind.Transfer ? c.ToAccountId : null, c.AmountCents!.Value, new(c.Frequency!.Value, from, c.To), Same<Prospera.Forecasting.Indexation>(c.Indexation), c.OwnRateBp ?? 0,
                c.Taxable == true ? FlowTax.Assessable : FlowTax.None)),
            ChangeKind.ChangeFlow => new ChangeFlow(id, subject, from, c.AmountCents, c.PercentBp),
            ChangeKind.EndFlow => new EndFlow(id, subject, from),
            ChangeKind.ChangeSpending => new ChangeSpending(id, c.SubjectId, from, c.To, c.AmountCents, c.PercentBp),
            ChangeKind.ChangePay => new ChangePay(id, subject, from, c.To, c.GrossYearlyCents, c.PercentBp),
            ChangeKind.AddPay => new AddPay(id, new(id, c.PersonId!.Value, c.Name!, c.ToAccountId!.Value, c.GrossYearlyCents!.Value, new(c.Frequency!.Value, from, c.To), c.NetPerPayCents,
                c.SacrificePerPayCents!.Value, c.SuperAccountId)),
            ChangeKind.BuyCar => new BuyCar(id, from, c.Name!, c.PriceCents!.Value, c.DepositCents!.Value, c.FromAccountId ?? Guid.Empty, c.RateBp!.Value, c.Months!.Value, c.Frequency!.Value,
                c.PaidFromAccountId ?? Guid.Empty, -c.GrowthBp!.Value, Owners()),
            ChangeKind.BuyProperty => new BuyProperty(id, from, c.Name!, c.PriceCents!.Value, c.DepositCents!.Value, c.FromAccountId ?? Guid.Empty, c.CostsCents!.Value, c.RateBp!.Value, c.Years!.Value,
                Same<Prospera.Forecasting.RepaymentType>(c.RepaymentType), c.InterestOnlyYears!.Value, c.PaidFromAccountId ?? Guid.Empty, Owners(), c.Investment!.Value, c.WeeklyRentCents!.Value,
                c.YearlyCostsCents!.Value, c.CapitalWorksYearlyCents!.Value, c.NewBuild!.Value, c.GrowthBp!.Value),
            _ => new SetAssumption(id, Same<Prospera.Forecasting.AssumptionKey>(c.Assumption), c.ValueBp!.Value),
        };

        IReadOnlyList<Owner> Owners() => [.. c.Owners.Select(o => new Owner(o.PersonId, o.BasisPoints, order[o.PersonId]))];
    }

    /// <summary>The engine's own enum, which has the contract's names.</summary>
    private static T Same<T>(Enum? value) where T : struct, Enum => Enum.Parse<T>(value!.ToString());

    // What the change record keeps.

    /// <summary>Every figure of a change, whatever its kind, so that two of them can be compared.</summary>
    public static IReadOnlyList<RecordedField> Describe(ScenarioChangeEntity c, PlanNames names)
    {
        return
        [
            new("subject", names.Subject(c)),
            new("name", c.Name),
            RecordedField.Date("from_date", c.From),
            RecordedField.Date("to_date", c.To),
            RecordedField.Percent("rate", c.RateBp),
            RecordedField.Percent("rate_move", c.DeltaBp),
            RecordedField.Cents("amount_cents", c.AmountCents),
            RecordedField.Percent("percentage", c.PercentBp),
            new("frequency", c.Frequency?.Words()),
            new("repayment_type", c.RepaymentType switch { null => null, RepaymentType.InterestOnly => "Interest only", _ => "Principal and interest" }),
            RecordedField.Date("interest_only_until", c.InterestOnlyUntil),
            RecordedField.Date("term_ends", c.TermEnds),
            RecordedField.Cents("costs_cents", c.CostsCents),
            new("from_account", NameOf(c.FromAccountId)),
            new("to_account", NameOf(c.ToAccountId)),
            new("paid_from", NameOf(c.PaidFromAccountId)),
            new("rises", c.Indexation switch { null => null, Indexation.None => "No", Indexation.Inflation => "With inflation", Indexation.Wages => "With wages", _ => $"{RecordedField.Percent("", c.OwnRateBp).Value} a year" }),
            new("taxable", YesNo(c.Taxable)),
            new("person", NameOf(c.PersonId)),
            RecordedField.Cents("gross_yearly_cents", c.GrossYearlyCents),
            RecordedField.Cents("net_per_pay_cents", c.NetPerPayCents),
            RecordedField.Cents("sacrifice_per_pay_cents", c.SacrificePerPayCents),
            new("super_account", NameOf(c.SuperAccountId)),
            RecordedField.Cents("price_cents", c.PriceCents),
            RecordedField.Cents("deposit_cents", c.DepositCents),
            new("loan_term", c.Months is { } months ? $"{months} months" : c.Years is { } years ? $"{years} years" : null),
            new("interest_only_years", c.InterestOnlyYears is > 0 and var only ? $"{only}" : null),
            RecordedField.Percent("growth", c.GrowthBp),
            RecordedField.Cents("yearly_costs_cents", c.YearlyCostsCents),
            new("investment", YesNo(c.Investment)),
            RecordedField.Cents("weekly_rent_cents", c.WeeklyRentCents),
            RecordedField.Cents("capital_works_yearly_cents", c.CapitalWorksYearlyCents),
            new("new_build", YesNo(c.NewBuild)),
            new("owners", c.Owners.Count == 0 ? null : string.Join(", ", c.Owners.OrderByDescending(o => o.BasisPoints).ThenBy(o => o.PersonId).Select(o => $"{NameOf(o.PersonId)} {RecordedField.Percent("", o.BasisPoints).Value}"))),
            RecordedField.Percent("assumed", c.ValueBp),
        ];

        string? NameOf(Guid? id) => id is { } given ? names.Of(given) ?? "Something since deleted" : null;
        static string? YesNo(bool? value) => value is { } given ? given ? "Yes" : "No" : null;
    }
}
