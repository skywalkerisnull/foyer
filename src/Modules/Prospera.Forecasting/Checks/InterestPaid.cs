namespace Prospera.Forecasting.Checks;

/// <summary>What the rate an account pays is worked out from.</summary>
/// <param name="Account">What it holds is positive. Its entries include the interest.</param>
/// <param name="Paid">The interest that was paid into it, positive.</param>
/// <param name="Doubtful">Days with something else about its interest, such as tax taken out or a correction: the payment there says nothing.</param>
/// <param name="Today">A payment long before it says nothing of what is paid now.</param>
/// <param name="Banks">Balances that are the bank's own, on the days they are for. A rate is only as right as the balance, so one of these has to agree with it.</param>
/// <param name="Unpaid">Times whose nights it is paid nothing for, such as while it was a loan's offset. A payment for any of those says nothing, and one that isn't there is none that is missing.</param>
public sealed record PaidRecords(Ledger Account, IReadOnlyList<Entry> Paid, IReadOnlyList<DateOnly> Doubtful, DateOnly Today, IReadOnlyList<Entry> Banks, IReadOnlyList<DaySpan>? Unpaid = null);

public enum PaidState
{
    /// <summary>It goes by the rate.</summary>
    Agrees,
    /// <summary>It is far less than the rate, as when a bonus isn't earned.</summary>
    Less,
    /// <summary>It is from before the rate, or part-way to it.</summary>
    Other,
    /// <summary>The records or the balance are too little to tell.</summary>
    Unknown,
}

/// <summary>One payment of interest.</summary>
/// <param name="From">The first night it is for.</param>
/// <param name="To">The last.</param>
/// <param name="LowestBp">The yearly rate it comes to is between this and <paramref name="HighestBp"/>, as far as rounding lets it be told. Null when it can't be.</param>
public sealed record PaidPeriod(DateOnly On, DateOnly From, DateOnly To, long Cents, int? LowestBp, int? HighestBp, PaidState State);

/// <summary>What some payments in a row came to a year, while the rate kept moving.</summary>
/// <param name="From">The first night they are for.</param>
/// <param name="IsBetween">It lies between the one before and the one after, so it may be some nights of each.</param>
public sealed record PaidMove(DateOnly From, int RateBp, bool IsBetween);

/// <summary>The yearly rate that an account has lately paid.</summary>
/// <param name="RateBp">To within five basis points of what the payments show.</param>
/// <param name="From">The first night that the payments show it for.</param>
/// <param name="Through">The last.</param>
/// <param name="Agreeing">How many payments go by it.</param>
/// <param name="Less">How many since the first of those were far less.</param>
/// <param name="Earlier">What it paid before that and since when, in date order, as far back as the payments tell it plainly.</param>
/// <param name="Periods">Every payment but the first, whose days nothing says.</param>
/// <param name="Moving">Empty for a rate that stays. While it moves from month to month the rate is only the last payment's, and this is what it came from, in date order and itself included:
/// from the last that three payments or more went by, if there was one.</param>
/// <param name="IsProven">Whether a balance of the bank's own agrees with the account's, on a day of these payments or after.</param>
public sealed record PaidRate(int RateBp, DateOnly From, DateOnly Through, int Agreeing, int Less, IReadOnlyList<RateStep> Earlier, IReadOnlyList<PaidPeriod> Periods, IReadOnlyList<PaidMove> Moving, bool IsProven);

public static partial class InterestChecker
{
    /// <summary>Rates are told apart in hundredths of a basis point here.</summary>
    private const long PartsOfBp = 100;
    /// <summary>How far apart two months of one rate can be besides rounding, at both ends. Banks nearly always move rates by five basis points or more.</summary>
    private const long Slack = PartsOfBp / 2;
    /// <summary>The same where some nights are in a leap year: divided by 366 they come to 1.3 basis points less at 5%.</summary>
    private const long LeapSlack = 3 * PartsOfBp / 2;
    /// <summary>A month that leaves more room than this says too little by itself to count.</summary>
    private const long WidestMonth = 25 * PartsOfBp;
    /// <summary>The room that what is said may have left.</summary>
    private const long WidestSaid = 10 * PartsOfBp;
    /// <summary>Interest and a bonus this many days apart are one payment.</summary>
    private const int OnePayment = 4;
    /// <summary>How old the last payment can be.</summary>
    private const int PaidLately = 100;
    private const int LeastPaidBp = 5, MostPaidBp = 1500;

    /// <summary>
    /// The rate an account has lately paid, or null where its records don't show one. Each payment is for the nights since the one before it,
    /// by the same sum as a loan's charge, and leaves a range that the rate is in. A rate is told only when two payments or more leave
    /// one in common, and four when it is far below what was paid before, because a bonus that wasn't earned looks the same. While
    /// no two do because the rate keeps moving, it is the last payment's own. Of
    /// the ways banks count the nights, the one under which most payments agree is taken; where two do as well and come to different rates, nothing is told.
    /// </summary>
    public static PaidRate? Paid(PaidRecords records)
    {
        var payments = Payments(records.Paid);
        if (payments.Count < 3 || payments[^1].On.DayNumber < records.Today.DayNumber - PaidLately) return null;
        var usual = Usual(payments);
        if (usual < Month - 2 || records.Account.Entries.Max(e => e.On) > Next(payments[^1].On, usual).AddDays(LateDays)) return null;

        var mirrored = records.Account with
        {
            OpeningCents = -records.Account.OpeningCents, Entries = [.. records.Account.Entries.Select(Owed)], Stated = [.. (records.Account.Stated ?? []).Select(Owed)],
        };
        // The nights go on to the last balance of the bank's, which is seldom from a day that interest was paid.
        var banks = records.Banks.Where(b => b.On <= records.Today).ToList();
        var through = banks.Select(b => b.On).Append(payments[^1].On).Max();
        var loan = new InterestRecords(mirrored, [], [new(mirrored.Opened, 1)], 1, [.. payments.Select(p => new Entry(p.On, p.Cents))], [], through);
        var (first, own) = (new Nights(loan, 0, false), new Nights(loan, 1, false));
        var ways = new List<PaidWay>
        {
            new(Told(first, p => (first.First(p.Before), first.First(p.Charge.On)))),
            new(Told(own, p => (own.First(p.Before), own.First(p.Charge.On)))),
        };
        // Some pay a few days after the month that it is for, on the first working day.
        if (IsMonthly(usual) && payments.TrueForAll(p => p.On.Day is <= 7 or >= 25)) ways.Add(new(Told(first, p => (MonthOf(p.Charge.On), MonthOf(p.Charge.On).AddMonths(1)))));

        var most = ways.Max(w => w.Fit);
        var told = ways.Where(w => w.Fit == most).Select(w => (Way: w, Level: w.Latest() ?? w.LastAlone())).ToList();
        if (told.Exists(t => t.Level is null) || told.Max(t => t.Level!.RateBp) - told.Min(t => t.Level!.RateBp) > RateMoveBp) return null;
        var (way, level) = told[0];
        // While the rate moves, one pair of months can agree by chance under the wrong way.
        if (level!.Agreeing == 1 && ways.Exists(w => w.Fit >= most - 1 && (w.LastAlone() is not { } other || Math.Abs(other.RateBp - level.RateBp) > RateMoveBp))) return null;
        if (level.RateBp is < LeastPaidBp or > MostPaidBp) return null;
        var rate = way.Describe(level);
        var since = rate.Moving.Count > 0 ? rate.Moving[0].From : rate.From;
        return rate with { IsProven = banks.Exists(b => b.On >= since && first.Closed(mirrored.Id, b.On) == -b.Cents) };

        static Entry Owed(Entry entry) => entry with { Cents = -entry.Cents };
        static DateOnly MonthOf(DateOnly paid) => paid.Day <= 7 ? new DateOnly(paid.Year, paid.Month, 1).AddMonths(-1) : new(paid.Year, paid.Month, 1);

        List<Told> Told(Nights nights, Func<(DateOnly Before, Charge Charge), (DateOnly From, DateOnly End)> days) =>
            [.. payments.Zip(payments.Skip(1), (before, charge) => days((before.On, charge)) is var (from, end) ? new Told(charge, from, end, nights, Known(nights, before, charge, from, end)) : null!)];

        bool Known(Nights nights, Charge before, Charge charge, DateOnly from, DateOnly end)
        {
            if (from < mirrored.Opened || end <= from || charge.On.DayNumber - before.On.DayNumber > usual * 3 / 2 || (charge.On.DayNumber - before.On.DayNumber) * 2 < usual) return false;
            if (IsUnpaid(from, end.AddDays(-1))) return false;
            if (records.Doubtful.Any(d => payments.LastOrDefault(p => p.On <= d) == charge || (d < charge.On && d >= charge.On.AddDays(-OnePayment)))) return false;
            for (var night = from; night < end; night = night.AddDays(1))
            {
                if (nights.Closed(mirrored.Id, night) is not <= 0) return false;
            }

            // Where payments are missing, other rows may be too, so its balance is only known where a statement says so.
            foreach (var (last, next) in payments.Zip(payments.Skip(1)))
            {
                if (next.On.DayNumber - last.On.DayNumber <= usual * 3 / 2 || IsUnpaid(last.On, next.On) || !nights.IsWorthPaying(last.On, next.On)) continue;
                if (from >= last.On ? !mirrored.Stated!.Any(s => s.On >= next.On.AddDays(-1) && Agrees(s)) : !mirrored.Stated!.Any(s => s.On <= last.On && Agrees(s))) return false;
            }

            // Between two statements, a balance is known when both agree.
            return (mirrored.Stated!.Where(s => s.On < from).MaxBy(s => s.On) is not { } then || Agrees(then)) && (mirrored.Stated!.Where(s => s.On >= from).OrderBy(s => s.On).ToList() is var later && (later.Count == 0 || Agrees(later.Find(s => s.On >= end) ?? later[^1])) && later.TakeWhile(s => s.On < end).All(Agrees));

            bool IsUnpaid(DateOnly first, DateOnly last) => records.Unpaid?.Any(u => u.Overlaps(new(first, last))) == true;

            bool Agrees(Entry stated) => nights.Closed(mirrored.Id, stated.On) == stated.Cents;
        }
    }

    /// <summary>Those of one day, or a few days apart, as one on the first of them.</summary>
    private static List<Charge> Payments(IReadOnlyList<Entry> paid)
    {
        var payments = new List<Charge>();
        foreach (var day in paid.GroupBy(p => p.On).OrderBy(g => g.Key))
        {
            var (cents, count) = (day.Sum(p => p.Cents), day.Count());
            if (payments.Count > 0 && day.Key.DayNumber - payments[^1].On.DayNumber <= OnePayment) payments[^1] = payments[^1] with { Cents = payments[^1].Cents + cents, Count = payments[^1].Count + count };
            else payments.Add(new(day.Key, cents, count));
        }

        return payments;
    }

    /// <summary>A payment and the range its rate is in, in parts of a basis point.</summary>
    private sealed class Told
    {
        public Told(Charge charge, DateOnly from, DateOnly end, Nights nights, bool known)
        {
            (Charge, From, End) = (charge, from, end);
            if (!known || nights.Bounds(from, end, charge) is not var (low, high, held)) return;
            var slack = DateTime.IsLeapYear(from.Year) || DateTime.IsLeapYear(end.Year) ? LeapSlack : Slack;
            (Low, High, HeldCents, IsKnown) = (Math.Max(0, low - slack), high + slack, held, true);
        }

        public Charge Charge { get; }
        public DateOnly From { get; }
        public DateOnly End { get; }
        public long Low { get; }
        public long High { get; }
        /// <summary>What it held on a night, on average.</summary>
        public long HeldCents { get; }
        public bool IsKnown { get; }
        /// <summary>Whether it says enough by itself to count.</summary>
        public bool Counts => IsKnown && High - Low <= WidestMonth;
    }

    /// <param name="Low">The rate is from this to <paramref name="High"/>.</param>
    /// <param name="First">Where its first payment is in the list, and its last.</param>
    private sealed record Level(long Low, long High, int First, int Last, int Agreeing, int Less)
    {
        public long Room => High - Low - 2 * Slack;

        /// <summary>The middle, or a whole five basis points where that is as likely.</summary>
        public int RateBp
        {
            get
            {
                var middle = (Low + High) / 2;
                var round = Rates.Portion(middle, 1, RateMoveBp * PartsOfBp) * RateMoveBp;
                return (int)(Math.Abs(round * PartsOfBp - middle) <= Math.Max(PartsOfBp / 2, Room / 2) ? round : Rates.Portion(middle, 1, PartsOfBp));
            }
        }

        /// <summary>Whether something is so much less that it isn't the bank's rate that moved.</summary>
        public bool IsFarAbove(Told told) => told.High * 5 < Low * 4;
    }

    /// <summary>The payments by one way of counting their nights.</summary>
    private sealed class PaidWay(List<Told> all)
    {
        /// <summary>How many payments in a row agree with the one before.</summary>
        public int Fit { get; } = Pairs(all.FindAll(t => t.Counts));

        private static int Pairs(List<Told> told) => told.Zip(told.Skip(1), (a, b) => Math.Max(a.Low, b.Low) <= Math.Min(a.High, b.High) ? 1 : 0).Sum();

        /// <summary>What was paid up to the last payment, or null when that isn't plain yet.</summary>
        public Level? Latest()
        {
            var end = all.Count - 1;
            if (end < 0 || !all[end].Counts) return null;
            var last = Run(end);
            if (IsPlain(last) && last.Agreeing >= Enough(last)) return last;

            // One or two months of far less, where such months came and went before.
            for (var less = 1; less <= 2 && end - less >= 0; less++)
            {
                if (!all[end - less].Counts) return null;
                var usual = Run(end - less);
                if (usual is { Less: > 0, Agreeing: >= 3 } && IsPlain(usual with { Less = usual.Less + less }) && all.Skip(end - less + 1).All(usual.IsFarAbove)) return usual with { Less = usual.Less + less, Last = end };
            }

            return null;
        }

        /// <summary>
        /// Two, or more where far more was paid before: a bonus can go unearned for some months in a row, and longer where it has before. More too after
        /// two that agree with nothing, as when the rate goes by the balance or a balance is out: then two alike can be chance.
        /// </summary>
        private int Enough(Level last)
        {
            var before = Enumerable.Range(0, last.First).Where(i => all[i].Counts).TakeLast(3).ToList();
            if (before.Exists(i => all[i].Low * 4 > last.High * 5)) return Run(before[^1]).Less > 0 ? 6 : 4;
            return before.Count >= 2 && before.TakeLast(2).All(i => Run(i).Agreeing < 2) ? 4 : 2;
        }

        /// <summary>
        /// The last payment by itself, or null where it is far from those before it: then it is a bonus that was earned again or wasn't. After far more, it takes as many
        /// payments as a rate that stays.
        /// </summary>
        public Level? LastAlone()
        {
            var end = all.Count - 1;
            if (end < 0 || !all[end].Counts || Alone(end) is not { Room: <= WidestSaid } last) return null;
            var near = Near(end).At;
            if (near.Count < 2) return null;
            var before = Enumerable.Range(0, near[0]).Where(i => all[i].Counts).TakeLast(3).ToList();
            if (before.Exists(i => Alone(i).IsFarAbove(all[near[0]])) && near.Count < (Near(before[^1]).Less > 0 ? 6 : 4)) return null;
            return last;
        }

        private Level Alone(int at) => new(all[at].Low, all[at].High, at, at, 1, 0);

        /// <summary>The payments up to one that are each not far from the next, in date order. One or two that are far less are passed over, and counted.</summary>
        private (List<int> At, int Less) Near(int end)
        {
            var (near, less, passed) = (new List<int> { end }, 0, 0);
            for (var i = end - 1; i >= 0; i--)
            {
                if (!all[i].Counts) continue;
                var next = Alone(near[0]);
                if (next.IsFarAbove(all[i]))
                {
                    if (++passed > 2) break;
                }
                else if (Alone(i).IsFarAbove(all[near[0]])) break;
                else
                {
                    near.Insert(0, i);
                    (less, passed) = (less + passed, 0);
                }
            }

            return (near, less);
        }

        /// <summary>What led to the last payment's rate, those in a row that agree as one, back to the last that three did.</summary>
        private IReadOnlyList<PaidMove> Moves(int end)
        {
            var groups = new List<(Level Level, int Count)>();
            foreach (var i in Enumerable.Reverse(Near(end).At))
            {
                var own = Alone(i);
                if (groups.Count > 0 && groups[0].Level is var next && Math.Max(next.Low, own.Low) <= Math.Min(next.High, own.High))
                {
                    groups[0] = (next with { Low = Math.Max(next.Low, own.Low), High = Math.Min(next.High, own.High), First = i }, groups[0].Count + 1);
                    continue;
                }

                if (groups.Count > 1 && groups[0].Count >= 3) break;
                groups.Insert(0, (own, 1));
            }

            return [.. groups.Select((g, i) => new PaidMove(all[g.Level.First].From, g.Level.RateBp, i > 0 && i < groups.Count - 1 && IsBetween(groups[i - 1].Level.RateBp, g.Level.RateBp, groups[i + 1].Level.RateBp)))];

            static bool IsBetween(int before, int rate, int after) => (before < rate && rate < after) || (before > rate && rate > after);
        }

        private static bool IsPlain(Level level) => level.Room <= WidestSaid && level.Agreeing > level.Less;

        /// <summary>The payments that agree with one, back from it for as long as they do. One or two that are far less are passed over when those before them agree again.</summary>
        private Level Run(int end)
        {
            var run = new Level(all[end].Low, all[end].High, end, end, 1, 0);
            var less = 0;
            for (var i = end - 1; i >= 0; i--)
            {
                if (!all[i].Counts) continue;
                var (low, high) = (Math.Max(run.Low, all[i].Low), Math.Min(run.High, all[i].High));
                if (low <= high) (run, less) = (run with { Low = low, High = high, First = i, Agreeing = run.Agreeing + 1, Less = run.Less + less }, 0);
                else if (!run.IsFarAbove(all[i]) || ++less > 2) break;
            }

            return run;
        }

        public PaidRate Describe(Level level)
        {
            var isAlone = level.Agreeing == 1;
            var periods = all.Select((t, i) => new PaidPeriod(t.Charge.On, t.From, t.End.AddDays(-1), t.Charge.Cents, t.IsKnown ? (int)(t.Low / PartsOfBp) : null, t.IsKnown ? (int)((t.High + PartsOfBp - 1) / PartsOfBp) : null, StateOf(t, i)));
            return new(level.RateBp, all[level.First].From, all[level.Last].End.AddDays(-1), level.Agreeing, level.Less, isAlone ? [] : Earlier(level), [.. periods], isAlone ? Moves(level.Last) : [], false);

            PaidState StateOf(Told told, int at) => !told.Counts ? PaidState.Unknown : at < level.First ? isAlone && level.IsFarAbove(told) ? PaidState.Less : PaidState.Other : told.High >= level.Low && told.Low <= level.High ? PaidState.Agrees : PaidState.Less;
        }

        /// <summary>
        /// Back from one rate to the one before, with one month at most that began at one and ended at the other. Where the balance changed much at the same time the
        /// bank may only pay another rate on that much, so there it ends.
        /// </summary>
        private IReadOnlyList<RateStep> Earlier(Level level)
        {
            var steps = new List<RateStep>();
            while (level.First > 0)
            {
                var (first, end) = (all[level.First], level.First - 1);
                if (!all[end].Counts) break;
                var before = Run(end);
                if (before.Agreeing < 2 && end > 0 && all[end - 1].Counts && IsBetween(all[end], all[end - 1], first)) before = Run(end - 1);
                if (before.Agreeing < 2 || !IsPlain(before) || before.RateBp == level.RateBp || IsAnotherBalance(all[before.Last].HeldCents, first.HeldCents)) break;
                steps.Insert(0, new(all[before.First].From, before.RateBp));
                level = before;
            }

            return steps;

            static bool IsBetween(Told told, Told a, Told b) => told.High >= Math.Min(a.Low, b.Low) && told.Low <= Math.Max(a.High, b.High);
            static bool IsAnotherBalance(long a, long b) => Math.Abs(a - b) * 5 > Math.Min(a, b);
        }
    }
}
