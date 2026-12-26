using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting.Checks;

/// <summary>What explains charges that don't fit without the bank being wrong. Each looks only at those nothing explained yet.</summary>
public static partial class InterestChecker
{
    /// <summary>How many charges in a row must fit one balance or rate before that is what they are put down to.</summary>
    private const int InARow = 3;

    private static bool Matches(Row row, long units) => Math.Abs(row.Net - Cents(units)) <= row.ToleranceCents;

    /// <summary>How far it is from what it would be without one of the offsets, or all of them.</summary>
    private static long? LeftWithoutOffsets(InterestRecords records, Nights nights, Row row)
    {
        var all = records.Offsets.Select(o => o.Id).ToList();
        return all.Count == 0 ? null : all.Select(id => (IReadOnlyList<Guid>)[id]).Append(all).Min(without => Math.Abs(row.Net - Cents(nights.Units(row.From, row.End, row.Charge, without: without))));
    }

    private static bool FitsWithoutOffsets(InterestRecords records, Nights nights, Row row) => LeftWithoutOffsets(records, nights, row) <= row.ToleranceCents;

    private static void FindFixed(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        foreach (var row in Out(rows).Where(r => r.From <= records.FixedUntil).ToList())
        {
            row.LeftCents = LeftWithoutOffsets(records, nights, row);
            if (row.LeftCents <= row.ToleranceCents) row.IsUnknown(UnknownReason.FixedRate);
            else row.LeftCents = null;
        }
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
    /// <param name="IsRuledOut">Whether statements show that the balance is right after all. The charges are then out.</param>
    private sealed record Run(PatternKind Kind, int Last, int Fits, long LeftCents, long BalanceCents, int RateBp, bool IsRuledOut = false);

    /// <summary>
    /// Three or more charges in a row that one wrong balance, or one other rate, explains. What went wrong may have begun or ended in
    /// the middle of a charge, so the one before them and the one after go with them when that explains it. Any other keeps its own
    /// difference: it is another mistake.
    /// </summary>
    private static List<Pattern> FindPatterns(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        // An ignored offset and a leap year say more than any balance or rate that comes to the same.
        var open = Out(rows).Where(r => !FitsWithoutOffsets(records, nights, r) && !Matches(r, nights.Units(r.From, r.End, r.Charge, leapYears: !nights.LeapYears))).ToHashSet();
        var found = new List<Pattern>();
        // The last run, while no charge has come out right since, and what is in its pattern.
        (Run? last, var members) = (null, new List<Row>());
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].State == ChargeState.Right) last = null;
            if (!open.Contains(rows[i])) continue;
            if (Likelier(Rate(i), Balance(i)) is not { } run)
            {
                if (last is not null && last.Last == i - 1 && Partway(rows[i], last, false, 0)) Add([rows[i]]);
                continue;
            }

            if (run.IsRuledOut)
            {
                (last, i) = (null, run.Last);
                continue;
            }

            var joined = rows.Skip(i).Take(run.Last - i + 1).Where(open.Contains).ToList();
            // A file that is missing for a month spans two charges.
            for (int at = i - 1, most = run.Kind == PatternKind.RecordsOut ? 2 : 1; at >= 0 && most > 0; at--)
            {
                if (rows[at].Reason == UnknownReason.ExtraCharge) continue;
                if (!open.Contains(rows[at]) || rows[at].State != ChargeState.Out) break;
                if (!Partway(rows[at], run, true, last?.RateBp ?? 0) && !(run.Kind == PatternKind.RecordsOut && IsSilent(records, rows[at]))) break;
                joined.Insert(0, rows[at]);
                most--;
            }

            if (!(last is not null && last.Kind == run.Kind && last.RateBp == run.RateBp && Math.Abs(last.BalanceCents - run.BalanceCents) * 20 <= Math.Abs(last.BalanceCents)))
            {
                members = [];
                found.Add(new(run.Kind, default, default, 0, run.BalanceCents, run.RateBp));
            }

            foreach (var row in joined)
            {
                row.LeftCents = run.Kind == PatternKind.Rate ? Math.Abs(row.Net - Cents(nights.Units(row.From, row.End, row.Charge, rates: [new(row.From, run.RateBp)])))
                    : Math.Abs(row.Net - Cents(nights.Units(row.From, row.End, row.Charge) + (run.BalanceCents * nights.EachCent(row.From, row.End, row.Charge))));
            }

            Add(joined);
            (last, i) = (run, run.Last);
        }

        return found;

        void Add(List<Row> more)
        {
            foreach (var row in more) row.IsUnknown(found[^1].Kind == PatternKind.Rate ? UnknownReason.RateDoubtful : UnknownReason.RecordsOut);
            members.AddRange(more);
            var entered = members.SelectMany(r => Days(r.From, r.End.AddDays(-1))).Select(d => records.Rates.RateOn(d)!.RateBp).Distinct().Take(2).ToList();
            found[^1] = found[^1] with
            {
                From = members[0].From, To = members[^1].End.AddDays(-1), Charges = members.Count, EnteredBp = entered.Count == 1 ? entered[0] : 0, DifferenceCents = members.Sum(r => r.DifferenceCents),
            };
        }

        // Whether it fits when what the run fits began, or ended, on some day of it. Before it began there may have been another rate.
        bool Partway(Row row, Run run, bool begins, int rateBefore) => Days(row.From, row.End).Any(day =>
        {
            var (from, to) = begins ? (day, row.End) : (row.From, day);
            if (run.Kind == PatternKind.RecordsOut) return Matches(row, nights.Units(row.From, row.End, row.Charge) + (run.BalanceCents * nights.EachCent(from, to, row.Charge)));
            var rest = begins ? nights.Units(row.From, day, row.Charge, rates: rateBefore > 0 ? [new(row.From, rateBefore)] : null) : nights.Units(day, row.End, row.Charge);
            return Matches(row, rest + nights.Units(from, to, row.Charge, rates: [new(from, run.RateBp)]));
        });

        // The one that fits more, then the closer. Some balance always fits as well when what is owed hardly changes, but a whole number
        // of basis points seldom does by chance, so a rate that is as good but for rounding comes first.
        static Run? Likelier(Run? rate, Run? balance) =>
            rate is null || rate.Fits < InARow ? balance
            : balance is null || rate.Fits > balance.Fits || (rate.Fits == balance.Fits && rate.LeftCents <= balance.LeftCents + rate.Fits) ? rate : balance;

        // Those that say something: one that can't be checked anyway is passed over, and one that is right has to stay so.
        IEnumerable<(int At, Row Row)> Telling(int from) => rows.Index().Skip(from).Select(r => (r.Index, r.Item)).Where(r => open.Contains(r.Item) || (r.Item.State == ChargeState.Right && r.Item.Correction is null));

        Run? Balance(int from)
        {
            // An offset whose records stop says more: what to import or record.
            if (rows[from].Quiet.Count > 0) return null;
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
            var agrees = records.Offsets.Where(o => o.CountsIn(second, rows[last].End.AddDays(-1))).Prepend(records.Loan).All(l => l.Stated?.Any(s => s.On >= second && nights.Closed(l.Id, s.On) == s.Cents) == true);
            return new(PatternKind.RecordsOut, last, fits.Count, fits.Sum(f => Math.Abs(f.Row.DifferenceCents - Rates.Portion(balance, f.Each, Parts))), balance, 0, agrees);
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
    /// Whether an account that usually has something every few days has nothing for far longer around a charge: its file for then is
    /// probably missing, and what was in it may have gone up and down.
    /// </summary>
    private static bool IsSilent(InterestRecords records, Row row) => records.Offsets.Where(o => o.CountsIn(row.From, row.End.AddDays(-1))).Prepend(records.Loan).Any(ledger =>
    {
        var days = ledger.Entries.Select(e => e.On).Distinct().Order().ToList();
        var gaps = days.Zip(days.Skip(1), (a, b) => (From: a, To: b, Days: b.DayNumber - a.DayNumber)).ToList();
        if (gaps.Count < InARow) return false;
        var usual = gaps.Select(g => g.Days).Order().ElementAt(gaps.Count / 2);
        return gaps.Exists(g => g.Days > Math.Max(Month / 2, 2 * usual) && g.From < row.End && g.To > row.From);
    });

    /// <summary>
    /// When the next charge fits another rate, that rate may have started in the middle of this one. It says more than anything this
    /// one fits by itself.
    /// </summary>
    private static void FindRecentRate(Nights nights, IReadOnlyList<Row> rows)
    {
        for (var i = 0; i + 1 < rows.Count; i++)
        {
            var row = rows[i];
            if (row.State != ChargeState.Out || row.Cause?.Kind is CauseKind.OffsetIgnored or CauseKind.OffsetStart or CauseKind.RateDate or CauseKind.LeapYear) continue;
            if (rows[i + 1] is not { State: ChargeState.Out, Cause: { Kind: CauseKind.OtherRate, RateBp: var rate } } || row.Cause?.RateBp == rate) continue;
            var best = Days(row.From.AddDays(1), row.End.AddDays(-1))
                .Select(day => new Cause(CauseKind.RateDate, Cents(nights.Units(row.From, day, row.Charge) + nights.Units(day, row.End, row.Charge, rates: [new(day, rate)])), rate, day)).MinBy(c => Math.Abs(row.Net - c.ExpectedCents));
            if (best is not null && Math.Abs(row.Net - best.ExpectedCents) is var left && left <= row.ToleranceCents && left * 4 <= Math.Abs(row.DifferenceCents)) row.Cause = best;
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
            // One that waits on an offset's records says what it is out by, and what settles that comes first.
            else if (missing && row.State == ChargeState.Out && row.Quiet.Count == 0) row.IsUnknown(UnknownReason.RecordsIncomplete);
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
                    foreach (var row in Out(rows).Where(r => ledger.CountsIn(Later(r.From, agreed.AddDays(1)), r.End.AddDays(-1)) && !(r.From >= next) && !(r.From >= right)).ToList()) row.IsUnknown(UnknownReason.StatementDiffers);
                }
            }
        }
    }
}
