using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting.Checks;

/// <summary>What explains charges that don't fit without the bank being wrong. Each looks only at those nothing explained yet.</summary>
public static partial class InterestChecker
{
    /// <summary>How many charges in a row must fit one balance or rate before that is what they are put down to.</summary>
    private const int InARow = 3;

    private static bool Matches(Row row, long units) => Math.Abs(row.Net - Cents(units)) <= row.ToleranceCents;

    private static bool FitsWithoutOffsets(InterestRecords records, Nights nights, Row row)
    {
        var all = records.Offsets.Select(o => o.Id).ToList();
        return all.Select(id => (IReadOnlyList<Guid>)[id]).Append(all).Any(without => without.Count > 0 && Matches(row, nights.Units(row.From, row.End, row.Charge, without: without)));
    }

    private static void FindFixed(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        foreach (var row in Out(rows).Where(r => r.From <= records.FixedUntil && FitsWithoutOffsets(records, nights, r)).ToList()) row.IsUnknown(UnknownReason.FixedRate);
    }

    /// <summary>
    /// Charges in a row that all fit when the days where one ends and the next begins are moved, and the last of them ends where it
    /// should. A charge posted on a Monday for days up to the Saturday, say: what it lacks, the next one has.
    /// </summary>
    private static void FindMovedDays(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        int[] tried = [0, .. Enumerable.Range(1, LateDays).SelectMany(n => new[] { -n, n })];
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].State != ChargeState.Out) continue;
            // After one whose days can't be told, it may begin on the day that one was due.
            int[] starts = i > 0 && rows[i - 1].State == ChargeState.Unknown ? [0, .. tried.Where(d => d != 0 && rows[i].From.AddDays(d) >= records.Loan.Opened && IsDue(rows[i].From.AddDays(d)))] : [0];
            var moved = starts.Select(s => Chain(i, s)).FirstOrDefault(c => c is not null);
            if (moved is null) continue;
            foreach (var (at, cause) in moved.Index())
            {
                // One that moves by as much at both ends may be within rounding as it is.
                if (rows[i + at].State == ChargeState.Out) (rows[i + at].State, rows[i + at].Cause) = (ChargeState.Timing, cause);
            }

            i += moved.Count - 1;
        }

        bool IsDue(DateOnly day) => day.Day == 1 || DayContext.LastOnOrBefore(day, records.ChargeDay) == day;

        List<Cause>? Chain(int i, int start)
        {
            var moved = new List<Cause>();
            for (var j = i; j < rows.Count && (rows[j].State == ChargeState.Out || (j > i && rows[j].State == ChargeState.Right)) && (j == i || rows[j].From == rows[j - 1].End); j++)
            {
                var row = rows[j];
                var from = row.From.AddDays(start);
                var stop = tried.Where(d => row.End.AddDays(d) > from && row.End.AddDays(d) <= nights.End && Matches(row, nights.Units(from, row.End.AddDays(d), row.Charge))).Select(d => (int?)d).FirstOrDefault();
                if (stop is not { } days) break;
                var end = row.End.AddDays(days);
                moved.Add(new(CauseKind.OtherDays, Cents(nights.Units(from, end, row.Charge)), From: from, To: end.AddDays(-1)));
                // Nothing after the last one shows where the next begins, so it has to end where a charge is due.
                if (days == 0 || (j == rows.Count - 1 && IsDue(end))) return moved;
                start = days;
            }

            return null;
        }
    }

    /// <summary>Whether this bank counts weekend money on the Monday: only when that puts more charges right than it spoils.</summary>
    private static void FindWeekends(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        if (records.Rates.Count == 0 || nights.OnMondays() is not { } mondays) return;
        bool Fits(Row row) => Matches(row, mondays.Units(row.From, row.End, row.Charge));
        var fit = Out(rows).Where(Fits).ToList();
        if (fit.Count < InARow + rows.Count(r => r.State == ChargeState.Right && r.Correction is null && !Fits(r))) return;
        foreach (var row in fit) (row.State, row.Cause) = (ChargeState.Timing, new(CauseKind.Weekend, Cents(mondays.Units(row.From, row.End, row.Charge))));
    }

    /// <param name="Last">Where the last charge that fits is.</param>
    /// <param name="Fits">How many that were out fit.</param>
    /// <param name="LeftCents">How far from fitting exactly they are, together.</param>
    private sealed record Run(PatternKind Kind, int Last, int Fits, long LeftCents, long BalanceCents, int RateBp);

    /// <summary>
    /// Three or more charges in a row that one wrong balance, or one other rate, explains. The one before them goes with them: what
    /// went wrong may have begun in the middle of it. So do those after them, until one comes out right.
    /// </summary>
    private static List<Pattern> FindPatterns(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        // An ignored offset and a leap year say more than any balance or rate that comes to the same.
        var open = Out(rows).Where(r => !FitsWithoutOffsets(records, nights, r) && !Matches(r, nights.Units(r.From, r.End, r.Charge, leapYears: !nights.LeapYears))).ToHashSet();
        var found = new List<Pattern>();
        var (active, balanced) = (false, new HashSet<Row>());
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].State == ChargeState.Right) active = false;
            if (!open.Contains(rows[i])) continue;
            if (Likelier(Rate(i), Balance(i)) is not { } run)
            {
                if (active) Mark(i, i, found[^1].Kind);
                continue;
            }

            var first = i;
            if (!active)
            {
                var before = i - 1;
                while (before >= 0 && rows[before].Reason == UnknownReason.ExtraCharge) before--;
                if (before >= 0 && open.Contains(rows[before])) first = before;
            }

            Mark(first, run.Last, run.Kind);
            var to = rows[run.Last].End.AddDays(-1);
            if (active && found[^1] is var same && same.Kind == run.Kind && same.RateBp == run.RateBp && Math.Abs(same.BalanceCents - run.BalanceCents) * 20 <= Math.Abs(same.BalanceCents))
                found[^1] = same with { To = to, Charges = same.Charges + run.Fits };
            else found.Add(new(run.Kind, rows[first].From, to, run.Fits, run.BalanceCents, run.RateBp));
            (active, i) = (true, run.Last);
        }

        return found;

        // The one that fits more, then the closer. Some balance always fits as well when what is owed hardly changes, but a whole number
        // of basis points seldom does by chance, so a rate that is as good but for rounding comes first.
        static Run? Likelier(Run? rate, Run? balance) =>
            rate is null || rate.Fits < InARow ? balance
            : balance is null || rate.Fits > balance.Fits || (rate.Fits == balance.Fits && rate.LeftCents <= balance.LeftCents + rate.Fits) ? rate : balance;

        void Mark(int from, int to, PatternKind kind)
        {
            foreach (var row in rows.Skip(from).Take(to - from + 1).Where(open.Contains)) row.IsUnknown(kind == PatternKind.Rate ? UnknownReason.RateDoubtful : UnknownReason.RecordsOut);
        }

        // Those that say something: one that can't be checked anyway is passed over, and one that is right has to stay so.
        IEnumerable<(int At, Row Row)> Telling(int from) => rows.Index().Skip(from).Select(r => (r.Index, r.Item)).Where(r => open.Contains(r.Item) || (r.Item.State == ChargeState.Right && r.Item.Correction is null));

        Run? Balance(int from)
        {
            const long Parts = Rates.UnitsPerCent * 366;
            var (low, high, fits, last) = (long.MinValue, long.MaxValue, new List<(Row Row, long Each)>(), from);
            foreach (var (at, row) in Telling(from))
            {
                var each = nights.EachCent(row.From, row.End, row.Charge);
                if (each == 0) break;
                var (least, most) = (Rates.Portion(row.DifferenceCents - row.ToleranceCents, Parts, each), Rates.Portion(row.DifferenceCents + row.ToleranceCents, Parts, each));
                if (least > high || most < low) break;
                (low, high) = (Math.Max(low, least), Math.Min(high, most));
                if (!open.Contains(row)) continue;
                fits.Add((row, each));
                last = at;
            }

            if (fits.Count < InARow) return null;
            var balance = Math.Clamp(Rates.Portion(fits.Sum(f => f.Row.DifferenceCents), Parts, fits.Sum(f => f.Each)), low, high);
            // Statements that agree with every account since it began show that the balances are right.
            var second = fits[1].Row.From;
            if (fits.Exists(f => balanced.Contains(f.Row))) return null;
            if (records.Offsets.Prepend(records.Loan).All(l => l.Stated?.Any(s => s.On >= second && nights.Closed(l.Id, s.On) == s.Cents) == true))
            {
                balanced.UnionWith(fits.Select(f => f.Row));
                return null;
            }

            return new(PatternKind.RecordsOut, last, fits.Count, fits.Sum(f => Math.Abs(f.Row.DifferenceCents - Rates.Portion(balance, f.Each, Parts))), balance, 0);
        }

        Run? Rate(int from)
        {
            if (nights.Implied(rows[from].From, rows[from].End, rows[from].Charge) is not { } implied || implied is <= 0 or > 10_000) return null;
            return Enumerable.Range(implied - 1, 3).Where(r => r > 0).Select(At).OrderByDescending(r => r.Fits).ThenBy(r => r.LeftCents).First();

            Run At(int rate)
            {
                var (fits, last, left) = (0, from, 0L);
                foreach (var (at, row) in Telling(from))
                {
                    var units = nights.Units(row.From, row.End, row.Charge, rates: [new(row.From, rate)]);
                    if (!Matches(row, units)) break;
                    if (!open.Contains(row)) continue;
                    (fits, last, left) = (fits + 1, at, left + Math.Abs(row.Net - Cents(units)));
                }

                return new(PatternKind.Rate, last, fits, left, 0, rate);
            }
        }
    }

    /// <summary>
    /// What is out after a missing charge, or an extra one that may be a repeated row, until one comes out right, and what is out where a statement and the records differ: from
    /// the last statement that agreed to the next that does, or to the next charge that comes out right.
    /// </summary>
    private static void FindIncomplete(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        var missing = false;
        foreach (var row in rows)
        {
            if (row.State == ChargeState.Right) missing = false;
            else if (row.Reason is UnknownReason.ChargeMissing or UnknownReason.ExtraCharge) missing = true;
            else if (missing && row.State == ChargeState.Out) row.IsUnknown(UnknownReason.RecordsIncomplete);
        }

        foreach (var ledger in records.Offsets.Prepend(records.Loan))
        {
            var agreed = ledger.Opened.AddDays(-1);
            foreach (var stated in (ledger.Stated ?? []).OrderBy(s => s.On))
            {
                if (nights.Closed(ledger.Id, stated.On) is not { } closed) continue;
                if (closed == stated.Cents) agreed = stated.On;
                else
                {
                    var next = ledger.Stated!.Where(s => s.On > stated.On && nights.Closed(ledger.Id, s.On) == s.Cents).Select(s => (DateOnly?)s.On).Min();
                    var right = rows.Where(r => r.State == ChargeState.Right && r.From >= stated.On).Select(r => (DateOnly?)r.From).FirstOrDefault();
                    foreach (var row in Out(rows).Where(r => r.End.AddDays(-1) > agreed && !(r.From >= next) && !(r.From >= right)).ToList()) row.IsUnknown(UnknownReason.StatementDiffers);
                }
            }
        }
    }
}
