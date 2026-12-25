namespace Prospera.Forecasting;

/// <summary>Some days through which a scenario changes week-to-week money by about the same. Both ends are included.</summary>
/// <param name="DifferenceCents">What is left over with the scenario less what is left over without it, over all of these days.</param>
/// <param name="LeftCents">What is left over with it.</param>
/// <param name="SparedCents">How much less envelopes spend because a repayment takes more of them. It is in the difference.</param>
/// <param name="CutCents">How much less is spent week to week for any other reason, such as a smaller envelope. It is in the difference too.</param>
/// <param name="ByPerson">Each person's part of the difference and of what envelopes spare, in the plan's order. The parts add up to them.</param>
/// <param name="FirstYear">The first 365 days as an average week; null for less than two years.</param>
/// <param name="LastYear">The same of the last 365.</param>
public sealed record MoneyStretch(DateOnly From, DateOnly To, long DifferenceCents, long LeftCents, long SparedCents, long CutCents,
    IReadOnlyList<(Guid Person, long Cents, long Spared)> ByPerson, YearOfMoney? FirstYear, YearOfMoney? LastYear)
{
    /// <summary>How much more there is to spend or save. What an envelope gives up to a repayment isn't spare.</summary>
    public long ToUseCents => DifferenceCents - SparedCents;

    /// <summary>In fewer days than these, whether a pay or a monthly bill falls in them says more than an average.</summary>
    public const int EnoughDays = 56;

    public int Days => To.DayNumber - From.DayNumber + 1;

    /// <summary>Whether it is too short to average: then only the whole difference means anything.</summary>
    public bool IsShort => Days < EnoughDays;

    /// <summary>An amount over these days as an average week.</summary>
    public long Weekly(long cents) => Rates.Portion(cents, 7, Days);
}

/// <summary>A year's average week, as <see cref="MoneyStretch"/> has it for all of its days.</summary>
public sealed record YearOfMoney(long DifferenceCents, long ToUseCents);

/// <summary>What a scenario does to the money that is left over.</summary>
/// <param name="Stretches">The whole run, in order, without gaps. One when it changes nothing.</param>
/// <param name="Once">What moves only once with the scenario and not without it, or by another amount, in order of date.</param>
/// <param name="TaxCents">How much more tax is refunded, or less is billed, through the run.</param>
public sealed record MoneyChange(IReadOnlyList<MoneyStretch> Stretches, IReadOnlyList<OnceMoney> Once, long TaxCents)
{
    private const long Dollar = 100;
    /// <summary>What two averages can differ by, a week, and still be told as one.</summary>
    private const long Alike = 500;
    private const int Month = 31;

    /// <param name="spared">What envelopes spend less each day because of repayments.</param>
    public static MoneyChange Between(DailyMoney plan, DailyMoney scenario, IReadOnlyDictionary<(DateOnly On, Guid Account), long>? spared = null)
    {
        var (start, end) = (plan.Result.Plan.Start, plan.Result.Plan.End);
        var pieces = new List<Piece>();
        var from = start;
        foreach (var next in Breaks(plan.Result, scenario.Result).Where(d => d > start && d <= end).Append(end.AddDays(1)))
        {
            pieces.Add(new(from, next.AddDays(-1), scenario.Left(from, next.AddDays(-1)) - plan.Left(from, next.AddDays(-1)),
                Spared(from, next.AddDays(-1)).Sum(s => s.Cents)));
            from = next;
        }

        for (var i = 1; i < pieces.Count;)
        {
            if (!pieces[i - 1].IsLike(pieces[i]))
            {
                i++;
                continue;
            }

            pieces[i - 1] = pieces[i - 1].With(pieces[i]);
            pieces.RemoveAt(i);
            // It is another average now, so the one before may be like it.
            i = Math.Max(1, i - 1);
        }

        var once = plan.Once.Keys.Union(scenario.Once.Keys)
            .Select(k => (Now: plan.Once.GetValueOrDefault(k), Then: scenario.Once.GetValueOrDefault(k)))
            .Select(o => new OnceMoney((o.Then ?? o.Now)!.Name, (o.Then ?? o.Now)!.On, (o.Then?.Cents ?? 0) - (o.Now?.Cents ?? 0)));
        return new([.. pieces.Select(Stretch)], [.. once.Where(o => o.Cents != 0).OrderBy(o => o.On).ThenBy(o => o.Cents)], scenario.TaxCents - plan.TaxCents);

        MoneyStretch Stretch(Piece piece)
        {
            var years = piece.Days >= 2 * 365;
            var shares = Spared(piece.From, piece.To).Select(s => Shares.Split(s.Cents, plan.Result.Plan.Accounts.First(a => a.Id == s.Account).Owners)).ToList();
            return new(piece.From, piece.To, piece.Cents, scenario.Left(piece.From, piece.To), piece.Spared, plan.Spent(piece.From, piece.To) - scenario.Spent(piece.From, piece.To) - piece.Spared,
                [.. plan.Result.Plan.People.Select(p => (p.Id, scenario.Left(p.Id, piece.From, piece.To) - plan.Left(p.Id, piece.From, piece.To), shares.Sum(s => s.GetValueOrDefault(p.Id))))],
                years ? Year(piece.From) : null, years ? Year(piece.To.AddDays(-364)) : null);
        }

        YearOfMoney Year(DateOnly first)
        {
            var last = first.AddDays(364);
            var cents = scenario.Left(first, last) - plan.Left(first, last);
            return new(Rates.Portion(cents, 7, 365), Rates.Portion(cents - Spared(first, last).Sum(s => s.Cents), 7, 365));
        }

        // By the account it would have been spent from, whose owners share it.
        IEnumerable<(Guid Account, long Cents)> Spared(DateOnly first, DateOnly last) =>
            spared?.Where(s => s.Key.On >= first && s.Key.On <= last).GroupBy(s => s.Key.Account, (account, days) => (account, days.Sum(d => d.Value))) ?? [];
    }

    /// <summary>
    /// The days from which the runs can differ by another amount: when something that only one of them has begins, or has ended. That
    /// includes repayments, so also when a loan is paid off in one of them well before the other. Money that moves once is told apart, but
    /// the interest on it is lost or earned from then on.
    /// </summary>
    private static SortedSet<DateOnly> Breaks(ForecastResult plan, ForecastResult scenario)
    {
        var days = new SortedSet<DateOnly>();
        foreach (var schedule in Either(p => p.Flows.Where(f => !f.CaughtUp)).Select(f => f.Schedule).Concat(Either(p => p.Pays).Select(p => p.Schedule)))
        {
            days.Add(schedule.Starting > schedule.First ? schedule.Starting.Value : schedule.First);
            if (schedule.Frequency != Frequency.Once) After(schedule.Last);
        }

        foreach (var line in Either(p => p.Spending))
        {
            On(line.From);
            After(line.To);
        }

        foreach (var terms in Either(p => p.Accounts).Select(a => a.Terms))
        {
            foreach (var step in (terms as LoanTerms)?.Rates ?? (terms as SavingsTerms)?.BaseRates ?? []) days.Add(step.From);
            if (terms is LoanTerms loan) Of(loan);
        }

        var shifts = Either(p => p.Assumptions.RateShifts ?? []);
        foreach (var shift in shifts) days.Add(shift.From);
        // A shift reaches a loan once its rate is no longer fixed.
        if (shifts.Count > 0)
        {
            foreach (var loan in scenario.Plan.Accounts.Select(a => a.Terms).OfType<LoanTerms>()) Of(loan);
        }

        var (now, then) = (Comparison.Cleared(plan), Comparison.Cleared(scenario));
        foreach (var debt in now.Keys.Union(then.Keys))
        {
            var (was, will) = (now.GetValueOrDefault(debt), then.GetValueOrDefault(debt));
            // A month either way is only how repayments round.
            if (was is { } one && will is { } other && Math.Abs(one.DayNumber - other.DayNumber) <= Month) continue;
            After(was);
            After(will);
        }

        return days;

        HashSet<T> Either<T>(Func<Plan, IEnumerable<T>> which)
        {
            var some = which(plan.Plan).ToHashSet();
            some.SymmetricExceptWith(which(scenario.Plan));
            return some;
        }

        void On(DateOnly? day)
        {
            if (day is { } known) days.Add(known);
        }

        void After(DateOnly? last)
        {
            if (last < DateOnly.MaxValue) days.Add(last.Value.AddDays(1));
        }

        void Of(LoanTerms loan)
        {
            After(loan.FixedUntil);
            After(loan.InterestOnlyUntil);
            foreach (var change in loan.Changes ?? [])
            {
                days.Add(change.From);
                After(change.InterestOnlyUntil);
            }
        }
    }

    private readonly record struct Piece(DateOnly From, DateOnly To, long Cents, long Spared)
    {
        public int Days => To.DayNumber - From.DayNumber + 1;

        private bool IsShort => Days < MoneyStretch.EnoughDays;

        /// <summary>Whether it comes to less than a dollar, a week or in all.</summary>
        private bool IsQuiet => IsNothing(Cents) && IsNothing(Spared);

        public Piece With(Piece next) => new(From, next.To, Cents + next.Cents, Spared + next.Spared);

        public bool IsLike(Piece next)
        {
            // When something begins is worth knowing, however little it is.
            if (IsQuiet || next.IsQuiet) return IsQuiet && next.IsQuiet;
            if (!IsShort && !next.IsShort) return Math.Abs(Weekly(Cents) - next.Weekly(next.Cents)) <= Alike && Math.Abs(Weekly(Spared) - next.Weekly(next.Spared)) <= Alike;
            if (IsShort && next.IsShort) return false;
            var (few, many) = IsShort ? (this, next) : (next, this);
            return IsPartOf(few.Cents, many.Cents) && IsPartOf(few.Spared, many.Spared);

            // Give or take a month of it, because what is paid monthly may fall in a few days or not.
            bool IsPartOf(long some, long all) => Math.Abs(some - Rates.Portion(all, few.Days, many.Days)) <= Math.Abs(Rates.Portion(all, Month, many.Days));
        }

        private bool IsNothing(long cents) => Math.Abs(IsShort ? cents : Weekly(cents)) < Dollar;

        private long Weekly(long cents) => Rates.Portion(cents, 7, Days);
    }
}
