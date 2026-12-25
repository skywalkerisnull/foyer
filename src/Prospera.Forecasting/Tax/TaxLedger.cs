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
    private readonly Dictionary<Guid, long> _lossesHeld = [];
    private readonly List<TaxYearResult> _years = [];
    private readonly List<(TaxYearResult Year, Guid Account)> _toSettle = [];
    private Books _books = new();
    private bool _saidAssumed;

    public TaxLedger(Plan plan)
    {
        _plan = plan;
        _accounts = plan.Accounts.ToDictionary(a => a.Id);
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
        if (flow.Kind == FlowKind.Transfer) return;
        if (flow.Tax is FlowTax.RentalIncome or FlowTax.RentalCost) Add(_books.Rent, flow.RentalId!.Value, cents);
        else if (flow is { Tax: FlowTax.Assessable, Kind: FlowKind.Income }) Add(_books.Other, flow.Id, cents);
        else return;
        SayIfAssumed(day);
    }

    /// <summary>Counts interest and share income as they are posted.</summary>
    public void Posted(DayContext day, EventKind kind, Guid source, long cents)
    {
        if (kind == EventKind.InterestEarned) Add(_books.Interest, source, cents);
        else if (kind == EventKind.DividendIn) Add(_books.Dividends, source, cents);
        else if (kind == EventKind.InterestCharged && _rentalLoans.Contains(source)) Add(_books.LoanInterest, source, cents);
        else return;
        SayIfAssumed(day);
    }

    /// <summary>
    /// The part of the first year before the start, from the plan's own schedules: pays and flows as scheduled, and rental loans'
    /// interest on their opening balances. No balance changes.
    /// </summary>
    public void Estimate(DayContext day, IEnumerable<(Pay Pay, long GrossYearly, long? Net)> pays, IEnumerable<(Flow Flow, long Cents)> flows)
    {
        var from = new DateOnly(EndsIn - 1, 7, 1);
        if (from == _plan.Start) return;
        var to = _plan.Start.AddDays(-1);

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

        foreach (var id in _rentalLoans)
        {
            if (_accounts.GetValueOrDefault(id) is not { Terms: LoanTerms terms } loan) continue;
            var units = Rates.Accrue(LoanBehaviour.AccruesOn(day, loan), LoanBehaviour.RateOn(_plan, terms, _plan.Start).RateBp);
            Posted(day, EventKind.InterestCharged, id, -Rates.Interest(units * (_plan.Start.DayNumber - from.DayNumber)));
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
        if (day.Date is not { Month: 6, Day: 30 }) return;
        SayCapsPassed(day);
        Assess();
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
        day.Warn(WarningKind.AssumedTaxYear, day.Date, null, 0, $"Tax and super from {Name(EndsIn)} use {Name(Table.EndsIn)} rates");
    }

    private void Assess()
    {
        var rents = _plan.Rentals.Select(rental => (Rental: rental, Shares: Shares.Split(NetRent(rental), _accounts[rental.PropertyAccount].Owners))).ToList();
        foreach (var person in _plan.People)
        {
            var lines = Lines(person, rents);
            if (lines.Count == 0) continue;
            if (person.OtherDeductionsYearlyCents != 0) lines.Add(new(TaxLineKind.OtherDeduction, -person.OtherDeductionsYearlyCents, "Other deductions", null));

            var assessment = TaxCalculator.Assess(lines, Table);
            var withheld = _books.Withheld.GetValueOrDefault(person.Id);
            var partEstimated = TaxTables.YearEndingFor(_plan.Start) == EndsIn && _plan.Start is not { Month: 7, Day: 1 };
            var year = new TaxYearResult(person.Id, EndsIn, assessment.Lines, assessment, withheld, assessment.PayableCents - withheld, SettlementDay(),
                partEstimated, Table.Assumed);
            _years.Add(year);

            // Someone without a pay settles through an everyday account of theirs. With neither, there is nowhere to show it.
            var account = _plan.Pays.FirstOrDefault(p => p.PersonId == person.Id)?.Account
                ?? _plan.Accounts.FirstOrDefault(a => a.Type == AccountType.Cash && a.Owners.Any(o => o.PersonId == person.Id))?.Id;
            if (account is { } id) _toSettle.Add((year, id));
        }
    }

    private List<TaxLine> Lines(PlanPerson person, List<(Rental Rental, IReadOnlyDictionary<Guid, long> Shares)> rents)
    {
        var lines = new List<TaxLine>();
        foreach (var pay in _plan.Pays.Where(p => p.PersonId == person.Id).DistinctBy(p => p.Id))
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

        foreach (var flow in _plan.Flows.Where(f => f.Tax == FlowTax.Assessable).DistinctBy(f => f.Id))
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
        return _books.Rent.GetValueOrDefault(rental.Id)
            + (rental.LoanAccount is { } loan ? _books.LoanInterest.GetValueOrDefault(loan) : 0)
            - Rates.Portion(rental.CapitalWorksYearlyCents, owned, end.DayNumber + 1 - from.DayNumber);
    }

    /// <summary>The first settlement day after the year ends.</summary>
    private DateOnly SettlementDay()
    {
        var month = Math.Clamp(_plan.Assumptions.SettlementMonth, 1, 12);
        var year = month > 6 ? EndsIn : EndsIn + 1;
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
