namespace Prospera.Forecasting.Checks;

/// <summary>An offset account may have become one on another day than the records say.</summary>
public static partial class InterestChecker
{
    /// <param name="Explained">The charges that are out and fit with it, and what each comes to.</param>
    private sealed record Start(Guid Account, DateOnly From, IReadOnlyList<(Row Row, long Cents)> Explained)
    {
        public Cause Because(long cents) => new(CauseKind.OffsetStart, cents, From: From, Accounts: [Account]);
    }

    /// <summary>
    /// Charges that fit if an offset account had become one on another day. Two or more that agree on the day can't be called wrong
    /// until it is settled.
    /// </summary>
    /// <returns>The cause of each charge that such a day explains by itself, by its day. It stays out.</returns>
    private static Dictionary<DateOnly, Cause> FindStarts(InterestRecords records, Nights nights, IReadOnlyList<Row> rows)
    {
        while (true)
        {
            var found = records.Offsets.SelectMany(o => o.Spans.Select(s => StartOf(nights, rows, o, s))).OfType<Start>().OrderByDescending(s => s.Explained.Count).ToList();
            // Two accounts that explain the same charges as well as each other say nothing about either.
            var told = found.FindAll(s => !found.Exists(o => o != s && o.Explained.Count >= s.Explained.Count && o.Explained.Any(e => s.Explained.Any(x => x.Row.Charge.On == e.Row.Charge.On))));
            if (told.Find(s => s.Explained.Count > 1) is not { } start) return told.ToDictionary(s => s.Explained[0].Row.Charge.On, s => s.Because(s.Explained[0].Cents));
            foreach (var (row, cents) in start.Explained)
            {
                (row.Cause, row.LeftCents) = (start.Because(cents), Math.Abs(row.Net - cents));
                row.IsUnknown(UnknownReason.OffsetStart);
            }
        }
    }

    /// <summary>
    /// The one day that explains the most charges and spoils none that is right. Null when none does, when several do as well, or when
    /// no charge shows the account being taken off from then.
    /// </summary>
    /// <param name="span">The time as an offset whose first night is in question.</param>
    private static Start? StartOf(Nights nights, IReadOnlyList<Row> rows, Ledger offset, DaySpan span)
    {
        var tried = rows.Where(r => r.State == ChargeState.Out || (r.State == ChargeState.Right && r.Correction is null) || IsFirst(r)).ToList();
        if (!tried.Exists(r => r.State == ChargeState.Out)) return null;

        // Not before its records, nor while it was this loan's or another's at another time.
        var first = Later(tried[0].From, offset.Opened);
        foreach (var before in offset.Spans.Concat(offset.Elsewhere ?? []).Where(s => s.To < span.From)) first = Later(first, before.To!.Value.AddDays(1));
        var last = Earlier(tried[^1].End, span.To ?? tried[^1].End);

        var units = tried.ToDictionary(r => r.Charge.On, r => nights.Starting(r.From, r.End, r.Charge, offset.Id, span));
        var (best, most, isOnly) = (default(DateOnly), 0, false);
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            var (explained, missed, spoils) = (0, 0, false);
            foreach (var row in tried)
            {
                var cents = With(row, day);
                if (row.State == ChargeState.Right) spoils |= Math.Abs(row.Net - cents) > row.ToleranceCents;
                else if (Explains(row, cents)) explained++;
                else if (!IsFirst(row) && cents != row.ExpectedCents) missed++;
            }

            if (spoils || explained <= missed || explained < most) continue;
            (best, isOnly, most) = (day, explained > most, explained);
        }

        if (!isOnly || best >= tried[^1].End) return null;
        var fits = tried.Where(r => r.State != ChargeState.Right).Select(r => (Row: r, Cents: With(r, best))).Where(r => Explains(r.Row, r.Cents)).ToList();
        return fits.Count > 1 || TellsApart(fits[0].Row) ? new(offset.Id, best, fits) : null;

        long With(Row row, DateOnly day) => Cents(units[row.Charge.On][Math.Clamp(day.DayNumber - row.From.DayNumber, 0, row.Days)]);

        // Which days it covers isn't known, so it can agree with the others and can't speak against them.
        static bool IsFirst(Row row) => row is { State: ChargeState.Unknown, Reason: UnknownReason.FirstCharge };

        static bool Explains(Row row, long cents) => Math.Abs(row.Net - cents) is var left && left <= row.ToleranceCents && left * 4 <= Math.Abs(row.DifferenceCents);

        // One charge by itself says nothing when a night more or less hardly changes it: some day would always fit.
        bool TellsApart(Row row)
        {
            var (at, each) = (best.DayNumber - row.From.DayNumber, units[row.Charge.On]);
            return at <= 0 || at >= row.Days || Cents(each[at + 1] - each[at]) >= 5 * (2 * row.ToleranceCents + 1);
        }
    }
}
