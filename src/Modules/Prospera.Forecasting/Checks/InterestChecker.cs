using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting.Checks;

/// <summary>
/// Checks the interest a bank charged on a loan by the forecast's own rule: each night's closing debt less what the offset
/// accounts hold, times the rate, 365 days to every year, added up exactly and rounded once. A charge covers the nights from
/// the day of the charge before it to the night before its own day. A bank that charges at the end of a day counts that night
/// and not the first, and some divide a leap year's nights by 366. The first is taken to be its way when it explains at least three more
/// charges, and the second when it explains six more.
/// <para>
/// A charge is only called out when nothing in the records explains it as well: what several charges in a row have in common is
/// looked for first, because a balance or a rate that is wrong in the records makes every charge after it look wrong. So does an
/// offset account taken off before it was one.
/// </para>
/// </summary>
public static partial class InterestChecker
{
    /// <summary>A month, in days, until enough charges show how often they come.</summary>
    private const int Month = 30;
    /// <summary>How late a charge can be before it counts as missing.</summary>
    private const int LateDays = 7;
    /// <summary>How far from the days it should cover a charge is tried.</summary>
    private const int DaysTried = 3;
    /// <summary>How far from the day a rate was entered for it is tried.</summary>
    private const int RateDaysTried = 62;
    /// <summary>Lenders move rates in steps of this, so a rate that isn't a whole number of them from the one entered is only arithmetic.</summary>
    private const int RateMoveBp = 5;
    /// <summary>How long after a charge a correction can still be for it.</summary>
    private const int CorrectedWithin = 400;
    /// <summary>How many more charges must come out right before the nights are counted the other way.</summary>
    private const int ToChangeWay = 3;
    /// <summary>The same, before a leap year is divided by 366: banks here say in their terms that they don't.</summary>
    private const int ToCountLeapYears = 6;

    /// <summary>
    /// How far out rounding alone can put a charge: half a cent for each day, for a bank that rounds every day's interest, and a
    /// cent for the total.
    /// </summary>
    public static long Tolerance(int days) => (days + 1) / 2 + 1;

    public static InterestCheck Check(InterestRecords records)
    {
        var (first, own) = (Read(records, false, false), Read(records, true, false));
        var way = Better(Conclude(records, first, own), Conclude(records, own, first), ToChangeWay);
        if (!TouchesLeapYear(records)) return way.Check;

        var (firstLeap, ownLeap) = (Read(records, false, true), Read(records, true, true));
        return Better(way, Better(Conclude(records, firstLeap, ownLeap), Conclude(records, ownLeap, firstLeap), ToChangeWay), ToCountLeapYears).Check;

        // One more way of its own has to earn its place. A wrong rate or balance leaves no charge right either way, so everything
        // that explains one counts. Where they explain about as many, those that are right as they are say more than a pattern does,
        // and then so does an explanation that comes far closer: the wrong way puts a balance within rounding that the right one hits.
        static Conclusion Better(Conclusion now, Conclusion other, int more) =>
            other.Explained >= now.Explained + more || (other.Explained > now.Explained - more && (other.Right >= now.Right + more || (other.Explained >= more && now.LeftCents > (2 * other.LeftCents) + (now.Check.Charges.Count / 2)))) ? other : now;
    }

    /// <param name="Right">How many charges were right before anything was made of the rest.</param>
    /// <param name="Explained">How many are right, only timing, in a pattern, or what they would be without the offset.</param>
    /// <param name="LeftCents">How far from explained to the cent they all are, together.</param>
    private sealed record Conclusion(InterestCheck Check, int Right, int Explained, long LeftCents);

    /// <summary>The charges by one way of counting, before anything is made of those that don't fit.</summary>
    private sealed record Reading(Nights Nights, IReadOnlyList<Row> Rows, IReadOnlyList<ChargeGap> Gaps, IReadOnlyList<Entry> Corrections, bool OwnNight, bool LeapYears)
    {
        /// <summary>The days of the charges that are right. <see cref="Conclude"/> changes the rows, and not this.</summary>
        public IReadOnlySet<DateOnly> RightOn { get; } = Rows.Where(r => r.State == ChargeState.Right).Select(r => r.Charge.On).ToHashSet();

        public int Right => RightOn.Count;
    }

    /// <param name="From">The first night it covers.</param>
    /// <param name="End">The night after the last.</param>
    /// <param name="ExpectedCents">What it comes to; null when it is before the records.</param>
    private sealed record Row(Charge Charge, DateOnly From, DateOnly End, long? ExpectedCents, bool Assumed)
    {
        public ChargeState State { get; set; }
        public UnknownReason? Reason { get; set; }
        public Cause? Cause { get; set; }
        public Entry? Correction { get; set; }
        /// <summary>The offset accounts whose records stop before its last night.</summary>
        public IReadOnlyList<QuietOffset> Quiet { get; init; } = [];
        /// <summary>How far from what explains it the charge still is.</summary>
        public long? LeftCents { get; set; }

        public int Days => End.DayNumber - From.DayNumber;
        public long ToleranceCents => Tolerance(Days);
        public long Net => Charge.Net - (Correction?.Cents ?? 0);
        public long DifferenceCents => Net - ExpectedCents!.Value;

        public void IsUnknown(UnknownReason reason) => (State, Reason) = (ChargeState.Unknown, reason);
    }

    private static bool TouchesLeapYear(InterestRecords records) =>
        records.Charges.Count > 0 && Enumerable.Range(records.Loan.Opened.Year, Math.Max(0, records.Charges.Max(c => c.On).Year - records.Loan.Opened.Year) + 1).Any(DateTime.IsLeapYear);

    /// <summary>
    /// Interest is added up in parts of a cent that nights of 365 and of 366 to the year both come to exactly: 366 times
    /// <see cref="Rates.UnitsPerCent"/>.
    /// </summary>
    private static long Cents(long parts) => Rates.Portion(parts, 1, Rates.UnitsPerCent * 366);

    private static Reading Read(InterestRecords records, bool ownNight, bool leapYears)
    {
        var (charges, corrections) = Fold(records);
        var gaps = new List<ChargeGap>();
        var found = new List<Row>();
        var nights = new Nights(records, ownNight ? 1 : 0, leapYears);
        if (records.Rates.Count > 0)
        {
            var usual = Usual(charges);
            // A loan that began in the records is charged from the day it was drawn.
            Charge? counted = null;
            var (since, afterCharge) = (records.Loan.OpeningCents >= 0 ? nights.Drawn() : null, false);
            foreach (var charge in charges)
            {
                if (since == charge.On) since = null;
                var (one, gap) = One(records, nights, charge, since, afterCharge, usual);
                // The same amount again well before the next is due is the last one again, not half a month's.
                if (counted is not null && one.State == ChargeState.Out && charge.On.DayNumber - counted.On.DayNumber < usual - LateDays && Math.Abs(charge.Net - counted.Net) <= Tolerance(usual))
                    one.IsUnknown(UnknownReason.ExtraCharge);
                found.Add(one);
                if (gap is not null) gaps.Add(gap);
                if (one.Reason != UnknownReason.ExtraCharge) (since, afterCharge, counted) = (charge.On, true, charge);
            }

            if (since is { } last && Next(last, usual) is var due && due.AddDays(LateDays) <= records.Through && nights.IsCharged(last, due)) gaps.Add(new(last, records.Through));
        }

        return new(nights, found, gaps, corrections, ownNight, leapYears);
    }

    /// <param name="other">The charges with the nights counted the other way.</param>
    private static Conclusion Conclude(InterestRecords records, Reading reading, Reading other)
    {
        var (nights, rows) = (reading.Nights, reading.Rows);
        var loose = Attach(rows, reading.Corrections);
        FindFixed(records, nights, rows);
        if (reading.Right < other.Right + ToChangeWay)
        {
            foreach (var row in Out(rows).Where(r => other.RightOn.Contains(r.Charge.On)).ToList()) row.IsUnknown(UnknownReason.CountingUndecided);
        }

        var starts = FindStarts(records, nights, rows);
        FindMovedDays(records, nights, rows);
        FindWeekends(records, nights, rows);
        var patterns = FindPatterns(records, nights, rows);
        FindIncomplete(records, nights, rows);
        foreach (var row in Out(rows)) row.Cause = CauseOf(records, nights, row.Charge, row.From, row.End, starts.GetValueOrDefault(row.Charge.On));
        FindRecentRate(nights, rows);
        // Last, so that a quiet offset hides nothing that has an explanation of its own.
        foreach (var row in Out(rows).Where(r => r.Quiet.Count > 0).ToList()) row.IsUnknown(UnknownReason.OffsetRecordsStop);

        var hasTotal = Out(rows).Any() && patterns.TrueForAll(p => p.Kind != PatternKind.Rate);
        var total = hasTotal ? Out(rows).Sum(r => r.DifferenceCents) : 0;
        if (total > 0) total = Math.Max(0, total - loose.Where(c => c.Cents > 0 && c.On >= Out(rows).First().Charge.On).Sum(c => c.Cents));
        var explained = rows.Count(r => r.State is ChargeState.Right or ChargeState.Timing || r.Reason is UnknownReason.FixedRate or UnknownReason.RecordsOut or UnknownReason.RateDoubtful or UnknownReason.OffsetStart || r.Cause?.Kind == CauseKind.OffsetIgnored);
        return new(new([.. rows.Select(r => ToChecked(nights, r))], reading.Gaps, loose, patterns, reading.OwnNight, reading.LeapYears, hasTotal, total), reading.Right, explained, rows.Sum(Left));

        static long Left(Row row) => row.Reason is UnknownReason.BeforeRecords or UnknownReason.FirstCharge ? 0 : row.State == ChargeState.Right ? Math.Abs(row.DifferenceCents) : Math.Min(row.ToleranceCents, row.LeftCents ?? (row.Cause is { } cause ? Math.Abs(row.Net - cause.ExpectedCents) : row.ToleranceCents));
    }

    private static IEnumerable<Row> Out(IEnumerable<Row> rows) => rows.Where(r => r.State == ChargeState.Out);

    /// <summary>What it should have been is only told when its days and balances are known, or for the first charge and a quiet offset, as they probably are.</summary>
    private static CheckedCharge ToChecked(Nights nights, Row row)
    {
        var told = row.State != ChargeState.Unknown || row.Reason is UnknownReason.NoRate or UnknownReason.RateDoubtful or UnknownReason.OffsetRecordsStop or UnknownReason.FirstCharge or UnknownReason.OffsetStart;
        return new(row.Charge.On, row.From, row.Days, row.Charge.Cents, row.Charge.Count, row.Charge.Corrected + (row.Correction?.Cents ?? 0), row.Correction?.On ?? row.Charge.CorrectedOn,
            told ? row.ExpectedCents : null, row.Reason == UnknownReason.BeforeRecords ? 0 : row.ToleranceCents, row.State, row.Reason, row.Assumed,
            told ? nights.Implied(row.From, row.End, row.Charge) : null, told ? nights.Stretches(row.From, row.End, row.Charge) : [], row.State == ChargeState.Unknown && row.Reason != UnknownReason.OffsetStart ? null : row.Cause,
            row.Reason == UnknownReason.OffsetRecordsStop ? row.Quiet : []);
    }

    private sealed record Charge(DateOnly On, long Cents, int Count, long Corrected = 0, DateOnly? CorrectedOn = null)
    {
        public long Net => Cents - Corrected;
    }

    /// <summary>Charges on one day are one. One that was reversed in full and charged again soon after is one too, on its first day.</summary>
    private static (List<Charge> Charges, List<Entry> Corrections) Fold(InterestRecords records)
    {
        var charges = records.Charges.GroupBy(c => c.On).OrderBy(g => g.Key).Select(g => new Charge(g.Key, g.Sum(c => c.Cents), g.Count())).ToList();
        var corrections = records.Corrections.OrderBy(c => c.On).ToList();
        for (var i = 0; i + 1 < charges.Count; i++)
        {
            var (first, again) = (charges[i], charges[i + 1]);
            if (again.On.DayNumber - first.On.DayNumber > Month / 2) continue;
            if (corrections.Find(c => c.Cents == first.Cents && c.On >= first.On && c.On <= again.On) is not { } reversed) continue;
            corrections.Remove(reversed);
            charges[i] = first with { Corrected = first.Cents - again.Cents, CorrectedOn = again.On };
            charges.RemoveAt(i + 1);
        }

        return (charges, corrections);
    }

    /// <summary>The usual days between charges: the middle of the gaps, or a month when there are too few to say.</summary>
    private static int Usual(List<Charge> charges)
    {
        var gaps = charges.Zip(charges.Skip(1), (a, b) => b.On.DayNumber - a.On.DayNumber).Order().ToList();
        return gaps.Count < 3 ? Month : gaps[gaps.Count / 2];
    }

    private static bool IsMonthly(int usual) => usual is >= 28 and <= 31;

    private static DateOnly Next(DateOnly charge, int usual) => IsMonthly(usual) ? charge.AddMonths(1) : charge.AddDays(usual);

    /// <summary>When the charge before one was due.</summary>
    private static DateOnly Before(DateOnly charge, int usual, int chargeDay) =>
        !IsMonthly(usual) ? charge.AddDays(-usual)
        : DayContext.LastOnOrBefore(charge, chargeDay) == charge ? DayContext.LastOnOrBefore(charge.AddDays(-1), chargeDay)
        : charge.AddMonths(-1);

    private static DateOnly Earlier(DateOnly a, DateOnly b) => a < b ? a : b;

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    /// <param name="since">The day of the charge before it, or that the loan was drawn; null when nothing says.</param>
    /// <param name="afterCharge">Whether that is the day of another charge.</param>
    private static (Row Row, ChargeGap? Gap) One(InterestRecords records, Nights nights, Charge charge, DateOnly? since, bool afterCharge, int usual)
    {
        UnknownReason? reason = null;
        ChargeGap? gap = null;
        var due = Before(charge.On, usual, records.ChargeDay);
        var start = since ?? due;
        if (since is null)
        {
            if (nights.First(start) < records.Loan.Opened)
            {
                return (new(charge, records.Loan.Opened, charge.On, null, false) { State = ChargeState.Unknown, Reason = UnknownReason.BeforeRecords }, null);
            }

            reason = UnknownReason.FirstCharge;
        }
        else if (!Fits(start))
        {
            var days = charge.On.DayNumber - start.DayNumber;
            if (days * 2 > usual * 3)
            {
                reason = UnknownReason.ChargeMissing;
                if (due > start && nights.IsCharged(start, due)) gap = new(start, due.AddDays(-1));
                if (due > start) start = due;
            }
            // What the records begin with may not be when the loan did.
            else if (!afterCharge) reason = UnknownReason.FirstCharge;
            else if (days * 2 < usual) reason = UnknownReason.ExtraCharge;
        }

        var (from, end) = (nights.First(start), nights.First(charge.On));
        // A rate that is only assumed comes last: the others mean that even the right rate wouldn't tell.
        if (records.Offsets.Any(o => o.CountsIn(from, Earlier(end, o.Opened).AddDays(-1)))) reason ??= UnknownReason.OffsetBeforeRecords;
        // With the rate known, a quiet offset is only the reason once nothing else is.
        var quiet = records.Offsets.Where(o => o.QuietUntil is { } until && o.CountsIn(Later(from, until.AddDays(1)), end.AddDays(-1))).Select(o => new QuietOffset(o.Id, o.QuietUntil!.Value)).ToList();
        var assumed = from < records.Rates.Min(r => r.From);
        if (assumed) reason ??= quiet.Count > 0 ? UnknownReason.OffsetRecordsStop : UnknownReason.NoRate;

        var state = Fits(start) ? ChargeState.Right : reason is null ? ChargeState.Out : ChargeState.Unknown;
        return (new(charge, from, end, Cents(nights.Units(from, end, charge)), assumed) { State = state, Reason = state == ChargeState.Unknown ? reason : null, Quiet = quiet }, gap);

        bool Fits(DateOnly after) => Math.Abs(charge.Net - Cents(nights.Units(nights.First(after), nights.First(charge.On), charge))) <= Tolerance(charge.On.DayNumber - after.DayNumber);
    }

    /// <summary>
    /// The likeliest thing that brings a charge to within rounding, and explains at least three quarters of what it is out by. The
    /// closest wins. Another rate is only looked for when nothing else does, because some rate always comes close.
    /// </summary>
    /// <param name="start">The day an offset account may have become one, when that explains this charge.</param>
    private static Cause? CauseOf(InterestRecords records, Nights nights, Charge charge, DateOnly from, DateOnly end, Cause? start)
    {
        var (charged, tolerance) = (charge.Net, Tolerance(end.DayNumber - from.DayNumber));
        var units = nights.Units(from, end, charge);
        var difference = Math.Abs(charged - Cents(units));
        return RateDates().Concat(start is null ? [] : [start]).Concat(Offsets()).Concat(LeapYear()).Concat(OtherDays()).Concat(TransactionDays()).Concat(Weekends()).Where(Explains).MinBy(Left) ?? OtherRate();

        long Left(Cause cause) => Math.Abs(charged - cause.ExpectedCents);

        bool Explains(Cause cause) => Left(cause) <= tolerance && Left(cause) * 4 <= difference;

        // A step so small that a figure picked at random would land within rounding of one often explains nothing.
        bool TellsApart(long stepUnits) => Cents(stepUnits) >= 5 * (2 * tolerance + 1);

        IEnumerable<Cause> RateDates()
        {
            var steps = records.Rates.OrderBy(r => r.From).ToList();
            for (var i = 1; i < steps.Count; i++)
            {
                var step = steps[i];
                if (step.From.DayNumber < from.DayNumber - RateDaysTried || step.From.DayNumber > end.DayNumber + RateDaysTried) continue;
                // Nearest to the day entered first, so that is the one kept when several come to the same.
                foreach (var day in Days(from, end).OrderBy(d => Math.Abs(d.DayNumber - step.From.DayNumber)))
                {
                    if (day == step.From || day <= steps[i - 1].From || (i + 1 < steps.Count && day >= steps[i + 1].From)) continue;
                    var moved = steps.Select((s, at) => at == i ? s with { From = day } : s).ToList();
                    yield return new(CauseKind.RateDate, Cents(nights.Units(from, end, charge, rates: moved)), step.RateBp, day);
                }
            }
        }

        IEnumerable<Cause> Offsets()
        {
            var all = records.Offsets.Where(o => o.CountsIn(from, end.AddDays(-1))).Select(o => o.Id).ToList();
            var sets = all.Select(id => (IReadOnlyList<Guid>)[id]);
            foreach (var without in all.Count > 1 ? sets.Prepend(all) : sets) yield return new(CauseKind.OffsetIgnored, Cents(nights.Units(from, end, charge, without: without)), Accounts: without);
        }

        // The other way from the one the rest of the charges go by.
        IEnumerable<Cause> LeapYear()
        {
            if (Days(from, end.AddDays(-1)).Any(d => DateTime.IsLeapYear(d.Year)))
                yield return new(CauseKind.LeapYear, Cents(nights.Units(from, end, charge, leapYears: !nights.LeapYears)), DaysInYear: nights.LeapYears ? 365 : 366);
        }

        IEnumerable<Cause> OtherDays()
        {
            if (!TellsApart(units / (end.DayNumber - from.DayNumber))) yield break;
            var tried = Enumerable.Range(1, DaysTried).SelectMany(n => new[] { (n, 0), (-n, 0), (0, n), (0, -n) }).Append((1, 1)).Append((-1, -1));
            foreach (var (start, stop) in tried)
            {
                var (first, last) = (from.AddDays(start), end.AddDays(stop));
                if (first < records.Loan.Opened || last <= first || last > nights.End) continue;
                yield return new(CauseKind.OtherDays, Cents(nights.Units(first, last, charge)), From: first, To: last.AddDays(-1));
            }
        }

        IEnumerable<Cause> TransactionDays()
        {
            // The interest itself isn't a transaction to move.
            var interest = records.Charges.Select(c => (c.On, -c.Cents)).Concat(records.Corrections.Select(c => (c.On, c.Cents))).ToHashSet();
            foreach (var (account, entries) in records.Offsets.Select(o => (o.Id, o.Entries.AsEnumerable())).Prepend((records.Loan.Id, records.Loan.Entries.Where(e => !interest.Contains((e.On, e.Cents))))))
            {
                foreach (var entry in entries.Where(e => e.On >= from && e.On <= end))
                {
                    if (entry.On < end) yield return Moved(account, entry, entry.On, 1);
                    if (entry.On > from) yield return Moved(account, entry, entry.On.AddDays(-1), -1);
                }
            }
        }

        IEnumerable<Cause> Weekends()
        {
            if (nights.OnMondays() is { } mondays) yield return new(CauseKind.Weekend, Cents(mondays.Units(from, end, charge)));
        }

        // Counted a day later it isn't there on its own night; a day earlier, it is on the night before.
        Cause Moved(Guid account, Entry entry, DateOnly night, int days) =>
            new(CauseKind.TransactionDay, Cents(units + nights.Changed(night, charge, account, -days * entry.Cents)), Accounts: [account], Moved: entry, Days: days);

        Cause? OtherRate()
        {
            var used = Days(from, end.AddDays(-1)).Select(d => records.Rates.RateOn(d)!.RateBp).Distinct().ToList();
            if (used.Count != 1 || nights.Implied(from, end, charge) is not { } implied || implied > 10_000) return null;
            var rate = used[0] + (int)Rates.Portion(implied - used[0], 1, RateMoveBp) * RateMoveBp;
            var bearing = nights.Units(from, end, charge, rates: [new(from, 1)]);
            var cause = new Cause(CauseKind.OtherRate, Cents(bearing * rate), rate);
            return rate != used[0] && rate >= 0 && TellsApart(bearing * RateMoveBp) && Explains(cause) ? cause : null;
        }
    }

    private static IEnumerable<DateOnly> Days(DateOnly first, DateOnly last)
    {
        for (var day = first; day <= last; day = day.AddDays(1)) yield return day;
    }

    /// <summary>
    /// Gives a correction to the latest charge before it that it puts right, which is then right. The others stand on their own:
    /// nothing says what they are for.
    /// </summary>
    private static List<Entry> Attach(IReadOnlyList<Row> rows, IReadOnlyList<Entry> corrections)
    {
        var loose = new List<Entry>();
        foreach (var correction in corrections)
        {
            var one = Out(rows).LastOrDefault(r => r.Charge.On <= correction.On && correction.On.DayNumber - r.Charge.On.DayNumber <= CorrectedWithin && Math.Abs(r.DifferenceCents - correction.Cents) <= r.ToleranceCents);
            if (one is null) loose.Add(correction);
            else (one.State, one.Correction) = (ChargeState.Right, correction);
        }

        return loose;
    }

    /// <summary>The balances at the close of every day from the loan's first.</summary>
    private sealed class Nights
    {
        private readonly InterestRecords records;
        private readonly int first;
        private readonly int shift;
        private readonly long[] loan;
        private readonly long[][] offsets;
        /// <summary>What each offset takes off a night: nothing on one that it wasn't this loan's.</summary>
        private readonly long[][] counted;

        /// <param name="shift">1 when a charge counts the night of its own day, and not that of the charge before it.</param>
        /// <param name="leapYears">Whether a leap year's nights are divided by 366.</param>
        public Nights(InterestRecords records, int shift, bool leapYears)
        {
            (this.records, this.shift, LeapYears) = (records, shift, leapYears);
            first = records.Loan.Opened.DayNumber;
            var last = records.Charges.Select(c => c.On.DayNumber).Append(records.Through.DayNumber).Concat(records.Offsets.Prepend(records.Loan).SelectMany(l => l.Stated ?? []).Select(s => s.On.DayNumber)).Append(first).Max() + LateDays + 1;
            End = DateOnly.FromDayNumber(Math.Min(last, DateOnly.MaxValue.DayNumber));
            loan = Closing(records.Loan);
            offsets = [.. records.Offsets.Select(Closing)];
            counted = [.. records.Offsets.Select((o, i) => offsets[i].Select((held, at) => o.CountsOn(DateOnly.FromDayNumber(first + at)) ? Math.Max(0, held) : 0).ToArray())];
        }

        public bool LeapYears { get; }

        private static int DaysInYear(DateOnly night, bool leapYears) => leapYears && DateTime.IsLeapYear(night.Year) ? 366 : 365;

        /// <summary>One night's interest, in parts.</summary>
        private static long Accrue(long bearing, int rateBp, int daysInYear) => Rates.Accrue(bearing, rateBp) * (daysInYear == 366 ? 365 : 366);

        /// <summary>The day after the last one there are balances for.</summary>
        public DateOnly End { get; }

        /// <summary>An account holds nothing before its records.</summary>
        private long[] Closing(Ledger ledger)
        {
            var closing = new long[End.DayNumber - first];
            var opened = ledger.Opened.DayNumber - first;
            if (opened < closing.Length) closing[Math.Max(0, opened)] = ledger.OpeningCents;
            foreach (var entry in ledger.Entries)
            {
                var at = entry.On.DayNumber - first;
                if (at < closing.Length) closing[Math.Max(0, at)] += entry.Cents;
            }

            for (var i = 1; i < closing.Length; i++) closing[i] += closing[i - 1];
            return closing;
        }

        private Nights? mondays;

        /// <summary>The same with what moved in the offset accounts on a weekend counted on the Monday. Null when nothing did.</summary>
        public Nights? OnMondays()
        {
            if (!records.Offsets.Any(o => o.Entries.Any(e => Monday(e) != e))) return null;
            return mondays ??= new(records with { Offsets = [.. records.Offsets.Select(o => o with { Entries = [.. o.Entries.Select(Monday)] })] }, shift, LeapYears);

            static Entry Monday(Entry entry) => entry.On.DayOfWeek switch
            {
                DayOfWeek.Saturday => entry with { On = entry.On.AddDays(2) },
                DayOfWeek.Sunday => entry with { On = entry.On.AddDays(1) },
                _ => entry,
            };
        }

        /// <summary>What an account held at a day's end; null for a day there is nothing for.</summary>
        public long? Closed(Guid account, DateOnly day)
        {
            var at = day.DayNumber - first;
            var held = account == records.Loan.Id ? loan : offsets[IndexOf(account)];
            return at >= 0 && at < held.Length ? held[at] : null;
        }

        private int IndexOf(Guid account) => records.Offsets.Select(o => o.Id).ToList().IndexOf(account);

        /// <summary>
        /// The interest for some nights if an offset account had become one on each of them in turn, or after them all: one figure
        /// more than there are nights.
        /// </summary>
        /// <param name="span">The time as an offset that begins on another day.</param>
        public long[] Starting(DateOnly from, DateOnly to, Charge charge, Guid account, DaySpan span)
        {
            var i = IndexOf(account);
            var others = records.Offsets[i].Spans.Where(s => s != span).ToList();
            var nights = to.DayNumber - from.DayNumber;
            var units = new long[nights + 1];
            for (var k = 0; k < nights; k++) units[0] += Night(k, true);
            for (var k = 0; k < nights; k++) units[k + 1] = units[k] - Night(k, true) + Night(k, false);
            return units;

            long Night(int k, bool begun)
            {
                var night = from.AddDays(k);
                var at = night.DayNumber - first;
                var own = (begun && !(night > span.To)) || others.Exists(s => s.Has(night)) ? Math.Max(0, offsets[i][at]) : 0;
                return Accrue(Bears(Owed(night, charge), Offset(at, [account]) + own), records.Rates.RateOn(night)!.RateBp, DaysInYear(night, LeapYears));
            }
        }

        /// <summary>What one more cent owed all along would add, in parts.</summary>
        public long EachCent(DateOnly from, DateOnly to, Charge charge)
        {
            var units = 0L;
            for (var night = from; night < to; night = night.AddDays(1))
            {
                if (Bears(Owed(night, charge), Offset(night.DayNumber - first)) > 0) units += Accrue(1, records.Rates.RateOn(night)!.RateBp, DaysInYear(night, LeapYears));
            }

            return units;
        }

        /// <summary>The first night counted after a charge.</summary>
        public DateOnly First(DateOnly charge) => charge.AddDays(shift);

        /// <summary>The day the loan was drawn, as if the charge before it was then.</summary>
        public DateOnly? Drawn() => Array.FindIndex(loan, b => b < 0) is >= 0 and var at ? DateOnly.FromDayNumber(first + at - shift) : null;

        /// <summary>What was owed at a day's close. The charge being checked is no part of what it is worked out on.</summary>
        private long Owed(DateOnly night, Charge? charge) => Math.Max(0, -loan[night.DayNumber - first] - (charge?.On <= night ? charge.Cents : 0));

        private static long Bears(long owed, long offset) => Math.Max(0, owed - offset);

        private long Offset(int at, IReadOnlyList<Guid>? without = null)
        {
            var held = 0L;
            for (var i = 0; i < offsets.Length; i++)
            {
                if (without?.Contains(records.Offsets[i].Id) != true) held += counted[i][at];
            }

            return held;
        }

        /// <summary>The interest for the nights from one day to the one before another, exactly, in parts.</summary>
        public long Units(DateOnly from, DateOnly to, Charge? charge, IReadOnlyList<RateStep>? rates = null, IReadOnlyList<Guid>? without = null, bool? leapYears = null)
        {
            var units = 0L;
            for (var night = from; night < to; night = night.AddDays(1))
            {
                units += Accrue(Bears(Owed(night, charge), Offset(night.DayNumber - first, without)), (rates ?? records.Rates).RateOn(night)!.RateBp, DaysInYear(night, leapYears ?? LeapYears));
            }

            return units;
        }

        /// <summary>Whether leaving these days out would show.</summary>
        public bool IsCharged(DateOnly from, DateOnly to) => Cents(Units(from, to, null)) > Tolerance(to.DayNumber - from.DayNumber);

        /// <summary>How the interest changes when an account closed one night with this much more in it.</summary>
        public long Changed(DateOnly night, Charge charge, Guid account, long more)
        {
            var at = night.DayNumber - first;
            var (owed, held) = (Owed(night, charge), Offset(at));
            var before = Bears(owed, held);
            if (account == records.Loan.Id) owed = Math.Max(0, owed - more);
            else
            {
                var i = IndexOf(account);
                if (!records.Offsets[i].CountsOn(night)) return 0;
                var balance = offsets[i][at];
                held += Math.Max(0, balance + more) - Math.Max(0, balance);
            }

            return Accrue(Bears(owed, held) - before, records.Rates.RateOn(night)!.RateBp, DaysInYear(night, LeapYears));
        }

        /// <summary>The rate that gives an amount of interest, to the nearest basis point.</summary>
        public int? Implied(DateOnly from, DateOnly to, Charge charge)
        {
            var bearing = Units(from, to, charge, rates: [new(from, 1)]);
            return bearing > 0 && charge.Net >= 0 && Rates.Portion(charge.Net, Rates.UnitsPerCent * 366, bearing) is var rate and <= int.MaxValue ? (int)rate : null;
        }

        /// <summary>
        /// The rates between which an amount of interest is, for what rounding can do to it, in hundredths of a basis point, and what was held on a night on
        /// average. Null when nothing was. The amount is what an account was paid when it is entered as what is owed to its holder.
        /// </summary>
        public (long Low, long High, long HeldCents)? Bounds(DateOnly from, DateOnly to, Charge charge)
        {
            var (bearing, nights) = (Units(from, to, charge, rates: [new(from, 1)]), to.DayNumber - from.DayNumber);
            if (bearing <= 0) return null;
            var least = Math.Max(0, charge.Net - Tolerance(nights));
            return (Rate(least), Rate(charge.Net + Tolerance(nights)), bearing / 366 / nights);

            long Rate(long cents) => Rates.Portion(cents * PartsOfBp, Rates.UnitsPerCent * 366, bearing);
        }

        /// <summary>Whether what was held on some nights would have been paid something at the least rate that is told of.</summary>
        public bool IsWorthPaying(DateOnly from, DateOnly to) => Cents(Units(from, to, null, rates: [new(from, LeastPaidBp)])) > 0;

        public IReadOnlyList<Stretch> Stretches(DateOnly from, DateOnly to, Charge charge)
        {
            var stretches = new List<Stretch>();
            for (var night = from; night < to; night = night.AddDays(1))
            {
                var (owed, held, rate, year) = (Owed(night, charge), Offset(night.DayNumber - first), records.Rates.RateOn(night)!.RateBp, DaysInYear(night, LeapYears));
                var units = Rates.Accrue(Bears(owed, held), rate);
                if (stretches is [.., var last] && (last.OwedCents, last.OffsetCents, last.RateBp, last.DaysInYear) == (owed, held, rate, year)) stretches[^1] = last with { To = night, Days = last.Days + 1, Units = last.Units + units };
                else stretches.Add(new(night, night, 1, owed, held, rate, year, units));
            }

            return stretches;
        }
    }
}
