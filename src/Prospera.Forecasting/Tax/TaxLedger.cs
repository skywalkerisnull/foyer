using System.Globalization;
using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting;

/// <summary>
/// Gathers each financial year's income and deductions as the days pass, and at its end works out each person's tax. What is
/// left to settle is refunded or paid on the settlement day.
/// </summary>
internal sealed class TaxLedger
{
    /// <summary>
    /// The first financial year, by the year it ends in, in which the losses of some rentals can't reduce other income. From the
    /// forecast design, "Rental losses after the 2026 changes".
    /// </summary>
    private const int LossesHeldFrom = 2028;

    private readonly Plan _plan;
    private readonly Dictionary<Guid, PlanAccount> _accounts;
    private readonly HashSet<Guid> _rentalLoans;
    /// <summary>Those of the plan, and those that a scenario has ended altogether: what they brought before the start still counts.</summary>
    private readonly IReadOnlyList<Pay> _pays;
    private readonly IReadOnlyList<Flow> _flows;
    private readonly Dictionary<Guid, long> _lossesHeld = [];
    private readonly List<TaxYearResult> _years = [];
    private readonly List<(TaxYearResult Year, Guid Account)> _toSettle = [];
    private Books _books = new();
    private bool _saidAssumed;
    private bool _partEstimated;

    public TaxLedger(Plan plan)
    {
        _plan = plan;
        _accounts = plan.Accounts.ToDictionary(a => a.Id);
        _pays = [.. plan.Pays, .. plan.Records?.Pays ?? []];
        _flows = [.. plan.Flows, .. plan.Records?.Flows ?? []];
        _rentalLoans = [.. plan.Rentals.Select(r => r.LoanAccount).OfType<Guid>()];
        Open(plan.Start);
    }

    /// <summary>The figures for the financial year being gathered.</summary>
    public TaxYearTable Table { get; private set; } = null!;

    public IReadOnlyList<TaxYearResult> Years => _years;

    private int EndsIn { get; set; }

    /// <summary>Counts a payment, and gives the employer's contribution to super for it.</summary>
    public long Pay(DayContext day, Pay pay, Payslip slip)
    {
        SayIfAssumed(day);

        // The base is one employer's, so the parts of a pay that a change split share it: they have the same id.
        var counted = _books.Counted.GetValueOrDefault(pay.Id);
        var counts = Math.Clamp(Table.MaximumContributionBaseCents.Value - counted, 0, slip.GrossCents);
        var guarantee = Rates.Portion(counts, Table.SuperGuaranteeBp.Value, 10_000);

        Add(_books.Counted, pay.Id, counts);
        Add(_books.Gross, pay.Id, slip.GrossCents);
        Add(_books.Sacrificed, pay.Id, slip.SacrificeCents);
        Add(_books.Withheld, pay.PersonId, slip.WithheldCents);
        Add(_books.Concessional, pay.PersonId, guarantee + slip.SacrificeCents);
        if (_books.Concessional[pay.PersonId] > Table.ConcessionalCapCents.Value) _books.CapPassed.TryAdd(pay.PersonId, (day.Date, pay.SuperAccount));
        return guarantee;
    }

    /// <summary>Counts a flow for tax, if it is anything to do with it. The amount is signed.</summary>
    public void Flow(DayContext day, Flow flow, long cents)
    {
        if (_plan.WithoutTax || flow.Kind == FlowKind.Transfer) return;
        if (flow.Tax is FlowTax.RentalIncome or FlowTax.RentalCost) Add(_books.Rent, flow.RentalId!.Value, cents);
        else if (flow is { Tax: FlowTax.Assessable, Kind: FlowKind.Income }) Add(_books.Other, flow.Id, cents);
        else return;
        SayIfAssumed(day);
    }

    /// <summary>Counts interest and share income as they are posted.</summary>
    public void Posted(DayContext day, EventKind kind, Guid source, long cents)
    {
        if (_plan.WithoutTax) return;
        if (kind == EventKind.InterestEarned) Add(_books.Interest, source, cents);
        else if (kind == EventKind.DividendIn) Add(_books.Dividends, source, cents);
        else if (kind == EventKind.InterestCharged && _rentalLoans.Contains(source)) Add(_books.LoanInterest, source, cents);
        else return;
        SayIfAssumed(day);
    }

    /// <summary>
    /// The part of the first year before the start, from the plan's own schedules: pays and flows as scheduled, and the interest
    /// charged on rental loans in it, at their opening balances less any of it not yet repaid. What has accrued since the last charge is left for the run to
    /// charge. No balance changes.
    /// </summary>
    public void Estimate(DayContext day, IEnumerable<(Pay Pay, long GrossYearly, long? Net)> pays, IEnumerable<(Flow Flow, long Cents)> flows)
    {
        if (_plan.WithoutTax) return;
        var from = new DateOnly(EndsIn - 1, 7, 1);
        var to = _plan.Start > from ? _plan.Start.AddDays(-1) : _plan.Start;   // nothing is before a start on 1 July
        _partEstimated = _plan.Start > from;
        if (!_partEstimated) (pays, flows) = ([], []);

        foreach (var (pay, gross, net) in pays)
        {
            var slip = PayMaths.Slip(pay, gross, net, Table);
            for (var left = pay.Schedule.CountBetween(from, to); left > 0; left--) Pay(day, pay, slip);
        }

        foreach (var (flow, cents) in flows)
        {
            var times = flow.Schedule.CountBetween(from, to);
            if (times > 0) Flow(day, flow, cents * times);
        }

        if (_partEstimated && _plan.RunBack is { } before)
        {
            foreach (var (pay, times, _) in before.Pays)
            {
                var slip = PayMaths.Slip(pay, pay.GrossYearlyCents, pay.NetPerPayCents, Table);
                for (var left = times; left > 0; left--) Pay(day, pay, slip);
            }

            foreach (var (account, dividends, cents) in before.Earned ?? []) Add(dividends ? _books.Dividends : _books.Interest, account, cents);
            foreach (var (flow, times, _) in before.Flows) Flow(day, flow, (flow.Kind == FlowKind.Income ? flow.AmountCents : -flow.AmountCents) * times);
        }

        foreach (var id in _rentalLoans)
        {
            if (day.Records.Accounts.FirstOrDefault(a => a.Id == id) is not { Terms: LoanTerms terms } loan) continue;

            // A charge on 1 July is this year's, though its days are last year's. One on the start is in the opening balance, unless the
            // balance is known not to go that far: the run charges what it lacks.
            var charged = loan.Known is { } known && known.Through < _plan.Start ? known.Through : _plan.Start;
            var days = DayContext.LastOnOrBefore(charged, terms.ChargeDay).DayNumber - DayContext.LastOnOrBefore(from.AddDays(-1), terms.ChargeDay).DayNumber;
            var owed = LoanBehaviour.AccruesOn(day, loan) - LoanBehaviour.ChargedAndNotRepaid(day, loan);
            var interest = Rates.Interest(Rates.Accrue(owed, LoanBehaviour.RateOn(day.Records, terms, _plan.Start).RateBp) * days);
            if (interest <= 0) continue;
            Posted(day, EventKind.InterestCharged, id, -interest);
            _partEstimated = true;
        }
    }

    /// <summary>Step 2: refunds due today. Step 8: bills due today.</summary>
    public void Settle(DayContext day, EventKind kind)
    {
        foreach (var (year, account) in _toSettle)
        {
            if (year.SettledOn != day.Date || kind != (year.SettledCents < 0 ? EventKind.TaxRefund : EventKind.TaxBill)) continue;
            day.Post(kind, account, -year.SettledCents, SourceKind.TaxYear, year.PersonId, null, $"Tax {Name(year.EndsIn)}");
        }

        if (kind == EventKind.TaxBill) _toSettle.RemoveAll(s => s.Year.SettledOn == day.Date);
    }

    /// <summary>At the close of 30 June, works out the year and opens the next.</summary>
    public void Close(DayContext day)
    {
        if (_plan.WithoutTax || day.Date is not { Month: 6, Day: 30 }) return;
        SayCapsPassed(day);
        Assess(day);
        if (day.Date < _plan.End) Open(day.Date.AddDays(1));
        else _books = new();
    }

    /// <summary>Contributions of a last year that the run leaves unfinished.</summary>
    public void SayCapsPassed(DayContext day)
    {
        foreach (var person in _plan.People)
        {
            if (_books.CapPassed.TryGetValue(person.Id, out var passed))
            {
                day.Warn(WarningKind.ConcessionalCapPassed, passed.On, passed.Super, _books.Concessional[person.Id],
                    $"{person.Name}: before-tax super contributions in {Name(EndsIn)} pass the cap of {Dollars.Text(Table.ConcessionalCapCents.Value)}");
            }
        }
    }

    private void Open(DateOnly date)
    {
        _books = new();
        Table = TaxTables.For(date);
        EndsIn = TaxTables.YearEndingFor(date);
    }

    private void SayIfAssumed(DayContext day)
    {
        if (_saidAssumed || Table.EndsIn == EndsIn) return;
        _saidAssumed = true;
        var held = EndsIn > Table.EndsIn
            ? ". Tax thresholds and the super cap are held still while pay rises, so tax is likely overstated in later years"
            : "";
        day.Warn(WarningKind.AssumedTaxYear, day.Date, null, 0, $"Tax and super from {Name(EndsIn)} use {Name(Table.EndsIn)} rates{held}");
    }

    /// <summary>Says that a refund or bill for the year before the first one is still to come, which the plan can't know.</summary>
    public void SayIfLastYearIsDue(DayContext day)
    {
        if (_plan.WithoutTax) return;
        var due = SettlementDay(EndsIn - 1);
        if (due < _plan.Start || due > _plan.End) return;
        if (_pays.Count == 0 && _plan.Rentals.Count == 0 && _flows.All(f => f.Tax == FlowTax.None)) return;
        day.Warn(WarningKind.LastTaxYearLeftOut, _plan.Start, null, 0,
            string.Create(CultureInfo.InvariantCulture, $"The refund or bill for {Name(EndsIn - 1)}, settled by {due:d MMMM yyyy}, isn't included"));
    }

    private void Assess(DayContext day)
    {
        var rents = _plan.Rentals.Select(rental => (Rental: rental, Shares: Shares.Split(NetRent(rental), _accounts[rental.PropertyAccount].Owners))).ToList();
        foreach (var person in _plan.People)
        {
            var lines = Lines(person, rents);
            if (lines.Count == 0) continue;
            if (person.OtherDeductionsYearlyCents != 0) lines.Add(new(TaxLineKind.OtherDeduction, -person.OtherDeductionsYearlyCents, "Other deductions", null));

            var assessment = TaxCalculator.Assess(lines, Table);
            var withheld = _books.Withheld.GetValueOrDefault(person.Id);
            var partEstimated = _partEstimated && TaxTables.YearEndingFor(_plan.Start) == EndsIn;
            var year = new TaxYearResult(person.Id, EndsIn, assessment.Lines, assessment, withheld, assessment.PayableCents - withheld, SettlementDay(EndsIn),
                partEstimated, Table.Assumed, partEstimated ? AssumedFor(person) : []);
            _years.Add(year);

            if (SettlesThrough(person) is { } account) _toSettle.Add((year, account));
            else if (year.SettledCents != 0 && year.SettledOn <= _plan.End)
            {
                day.Warn(WarningKind.TaxNotSettled, year.SettledOn, null, year.SettledCents, year.SettledCents > 0
                    ? $"{person.Name}: no account to pay {Dollars.Text(year.SettledCents)} of tax for {Name(EndsIn)} from"
                    : $"{person.Name}: no account for a tax refund of {Dollars.Text(-year.SettledCents)} for {Name(EndsIn)}");
            }
        }
    }

    private IReadOnlyList<string> AssumedFor(PlanPerson person)
    {
        if (_plan.RunBack is not { } before) return [];
        var owned = _plan.Rentals.Where(r => _accounts[r.PropertyAccount].Owners.Any(o => o.PersonId == person.Id && o.BasisPoints > 0)).Select(r => r.Id).ToHashSet();
        return [.. before.Pays.Where(p => p.Assumed && p.What.PersonId == person.Id).Select(p => p.What.Name),
            .. before.Flows.Where(f => f.Assumed && f.What.RentalId is { } rental && owned.Contains(rental)).Select(f => f.What.Name)];
    }

    /// <summary>
    /// The account a person's tax is settled through: their first pay's; without one, an account of theirs that received the
    /// year's income, an everyday one if there is; then any everyday account of theirs, joint ones included.
    /// </summary>
    private Guid? SettlesThrough(PlanPerson person)
    {
        if (_pays.FirstOrDefault(p => p.PersonId == person.Id) is { } pay) return pay.Account;

        var theirs = _plan.Accounts.Where(a => a.Owners.Any(o => o.PersonId == person.Id && o.BasisPoints > 0)).ToList();
        var received = _books.Interest.Keys
            .Concat(_books.Dividends.Keys.Select(id => (_accounts[id].Terms as GrowthTerms)?.IncomePaidTo).OfType<Guid>())
            .Concat(_flows.Where(f => f.Kind == FlowKind.Income && (_books.Other.ContainsKey(f.Id) || _books.Rent.ContainsKey(f.RentalId ?? Guid.Empty)))
                .Select(f => f.Account)).ToHashSet();
        return (theirs.Where(a => a.Type.HoldsCash() && received.Contains(a.Id)).OrderBy(a => a.Type != AccountType.Cash).FirstOrDefault()
            ?? theirs.FirstOrDefault(a => a.Type == AccountType.Cash))?.Id;
    }

    private List<TaxLine> Lines(PlanPerson person, List<(Rental Rental, IReadOnlyDictionary<Guid, long> Shares)> rents)
    {
        var lines = new List<TaxLine>();
        foreach (var pay in _pays.Where(p => p.PersonId == person.Id).DistinctBy(p => p.Id))
        {
            Line(TaxLineKind.Pay, _books.Gross.GetValueOrDefault(pay.Id), pay.Name, pay.Id);
            Line(TaxLineKind.SalarySacrifice, -_books.Sacrificed.GetValueOrDefault(pay.Id), pay.Name, pay.Id);
        }

        var (held, rent) = (0L, 0L);   // this year's losses that must wait, and the rest of the person's rent
        foreach (var (rental, shares) in rents)
        {
            var share = shares.GetValueOrDefault(person.Id);
            Line(TaxLineKind.NetRent, share, _accounts[rental.PropertyAccount].Name, rental.Id);
            if (share < 0 && !rental.LossesReduceOtherIncome && EndsIn >= LossesHeldFrom) held -= share;
            else rent += share;
        }

        var waiting = _lossesHeld.GetValueOrDefault(person.Id) + held;
        var used = Math.Clamp(rent, 0, waiting);
        _lossesHeld[person.Id] = waiting - used;
        Line(TaxLineKind.RentalLossCarried, held - used, "Rental losses carried forward", null);

        foreach (var account in _plan.Accounts)
        {
            Line(TaxLineKind.Interest, Share(_books.Interest, account.Id, account), account.Name, account.Id);
            Line(TaxLineKind.Dividends, Share(_books.Dividends, account.Id, account), account.Name, account.Id);
        }

        foreach (var flow in _flows.Where(f => f.Tax == FlowTax.Assessable).DistinctBy(f => f.Id))
            Line(TaxLineKind.OtherIncome, Share(_books.Other, flow.Id, _accounts[flow.Account]), flow.Name, flow.Id);

        return lines;

        void Line(TaxLineKind kind, long cents, string label, Guid? source)
        {
            if (cents != 0) lines.Add(new(kind, cents, label, source));
        }

        long Share(Dictionary<Guid, long> amounts, Guid id, PlanAccount account) =>
            amounts.TryGetValue(id, out var cents) ? Shares.Split(cents, account.Owners).GetValueOrDefault(person.Id) : 0;
    }

    /// <summary>Rent less costs, the loan's interest and the year's capital works, which count from the purchase.</summary>
    private long NetRent(Rental rental)
    {
        var (from, end) = (new DateOnly(EndsIn - 1, 7, 1), new DateOnly(EndsIn, 6, 30));
        var owned = Math.Max(0, end.DayNumber + 1 - Math.Max(from.DayNumber, (rental.From ?? from).DayNumber));
        var owing = Math.Max(0, Math.Min(end.DayNumber, (rental.InterestUntil ?? end).DayNumber) + 1 - from.DayNumber);
        return _books.Rent.GetValueOrDefault(rental.Id)
            + (rental.LoanAccount is { } loan ? _books.LoanInterest.GetValueOrDefault(loan) : 0)
            - Rates.Portion(rental.CapitalWorksYearlyCents, owned, end.DayNumber + 1 - from.DayNumber)
            - Rates.Portion(rental.InterestYearlyCents, owing, end.DayNumber + 1 - from.DayNumber);
    }

    /// <summary>The first settlement day after the year ends.</summary>
    private DateOnly SettlementDay(int endsIn)
    {
        var month = Math.Clamp(_plan.Assumptions.SettlementMonth, 1, 12);
        var year = month > 6 ? endsIn : endsIn + 1;
        return new(year, month, Math.Clamp(_plan.Assumptions.SettlementDay, 1, DateTime.DaysInMonth(year, month)));
    }

    private static string Name(int endsIn) => $"{endsIn - 1:0000}–{endsIn % 100:00}";

    private static void Add(Dictionary<Guid, long> amounts, Guid id, long cents) => amounts[id] = amounts.GetValueOrDefault(id) + cents;

    /// <summary>One financial year so far. By pay, person, flow, rental or account id, as named.</summary>
    private sealed class Books
    {
        public Dictionary<Guid, long> Gross { get; } = [];          // by pay
        public Dictionary<Guid, long> Sacrificed { get; } = [];     // by pay
        public Dictionary<Guid, long> Counted { get; } = [];        // by pay: what the guarantee has been worked on
        public Dictionary<Guid, long> Withheld { get; } = [];       // by person
        public Dictionary<Guid, long> Concessional { get; } = [];   // by person
        public Dictionary<Guid, (DateOnly On, Guid? Super)> CapPassed { get; } = [];
        public Dictionary<Guid, long> Interest { get; } = [];       // by account
        public Dictionary<Guid, long> Dividends { get; } = [];      // by account
        public Dictionary<Guid, long> LoanInterest { get; } = [];   // by account; negative
        public Dictionary<Guid, long> Rent { get; } = [];           // by rental; costs are negative
        public Dictionary<Guid, long> Other { get; } = [];          // by flow
    }
}
