using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Holdings.Reports;

/// <summary>A trade that comes in, and an entry here of the same kind, day and units that no row of the report stands for.</summary>
internal sealed record PossibleRepeat(HoldingEntryEntity New, HoldingEntryEntity Here);

/// <summary>What a report would do to one security in one account.</summary>
/// <param name="Entries">What comes in, oldest first, without ids of their account and security.</param>
/// <param name="Before">Which of them stands for the units there were before the report's trades; null when none has to.</param>
/// <param name="Here">The entries here that the report has too.</param>
/// <param name="LeftOut">Trades whose word a person left out.</param>
/// <param name="Unknown">The words that nobody has said the meaning of.</param>
/// <param name="NoAmount">Rows that don't say what was paid.</param>
/// <param name="ReportUnitsE8">What the report holds; null when it doesn't say.</param>
/// <param name="UnitsE8">What there would be here on that day.</param>
/// <param name="Prices">What the report says a unit was worth, and on which day.</param>
/// <param name="Problem">Why it can't come in as it is.</param>
internal sealed record SecurityPlan(
    string Code, string Name, IReadOnlyList<HoldingEntryEntity> Entries, HoldingEntryEntity? Before, IReadOnlyList<Guid> Here, int LeftOut, IReadOnlyList<string> Unknown, IReadOnlyList<int> NoAmount,
    long? ReportUnitsE8, long UnitsE8, IReadOnlyList<PricePoint> Prices, BookProblem? Problem)
{
    /// <summary>What comes in that may be here already, under another amount or reference.</summary>
    public IReadOnlyList<PossibleRepeat> Repeats { get; init; } = [];
    /// <summary>Trades typed here, in the time the report's own trades cover, that it doesn't have: each may be one that comes in, typed on another day.</summary>
    public IReadOnlyList<HoldingEntryEntity> NotInReport { get; init; } = [];
    /// <summary>The day on which units are said to have been owned already, when some of what comes in is from before it: it may be counted in them.</summary>
    public DateOnly? OwnedLater { get; init; }
    /// <summary>
    /// A newer report settled how many units there are, and what comes in from this one changes that. The two can agree on this report's day all the same: neither has the
    /// trades between them.
    /// </summary>
    public bool ChangesNewer { get; init; }

    /// <summary>How many more units there would be than the report has, or fewer; zero when they agree or it doesn't say.</summary>
    public long OutByE8 => ReportUnitsE8 is { } said ? UnitsE8 - said : 0;
}

/// <summary>Works out what a report adds to what is here, one security at a time. Changes nothing.</summary>
internal static class ReportPlanner
{
    /// <summary>How far off a day somebody typed may be and still be asked about, outside the report's own time.</summary>
    private const int DaysOff = 7;

    /// <param name="held">What the report has of it; null when its holdings sheet doesn't.</param>
    /// <param name="hasHoldings">Whether the report has a sheet of holdings, so that one that isn't on it is held no more.</param>
    /// <param name="here">Every entry of the security in this account.</param>
    /// <param name="asAt">The day the units held are of: the last one in the whole report. A price can be from before the last trades, and says nothing of the units.</param>
    /// <param name="newest">The last day of the newest report brought into this account; null without one.</param>
    /// <param name="firstTrade">The day of the first trade in the whole report, from which it has them all; null without one.</param>
    /// <param name="typed">Which of the entries here a person typed, and could be a row of the report.</param>
    public static SecurityPlan Plan(string code, ReportHolding? held, bool hasHoldings, IReadOnlyList<ReportTrade> trades, IReadOnlyDictionary<string, HoldingEntryKind> answers,
        IReadOnlyList<HoldingEntryEntity> here, IReadOnlyList<SecuritySplitEntity> splits, IReadOnlyList<SecurityPriceEntity> prices, DateOnly asAt, DateOnly? newest = null, DateOnly? firstTrade = null,
        IReadOnlySet<Guid>? typed = null)
    {
        var (entries, unknown, noAmount, alreadyHere, leftOut) = (new List<HoldingEntryEntity>(), new List<string>(), new List<int>(), new List<Guid>(), 0);
        var rows = new List<HoldingEntryEntity>();
        foreach (var trade in trades)
        {
            if (Movement.Of(trade.Movement, answers) is not { } kind)
            {
                if (!unknown.Contains(trade.Movement, StringComparer.OrdinalIgnoreCase)) unknown.Add(trade.Movement);
            }
            else if (kind == HoldingEntryKind.Unspecified) leftOut++;
            else if (Entry(trade, kind) is not { } entry) noAmount.Add(trade.Row);
            else rows.Add(entry);
        }

        // Each entry here answers for one row, so two equal trades on a day stay two. The surest are paired first, or one that only looks the same could take their place.
        var (left, fresh, repeats) = (here.OrderBy(e => e.Date).ThenBy(e => e.Id).ToList(), rows.ToList(), new List<PossibleRepeat>());
        Pair(row => left.Find(e => HasSameReference(e, row) && e.UnitsE8 == row.UnitsE8) ?? left.Find(e => HasSameReference(e, row)), (_, same) => alreadyHere.Add(same.Id));
        // A row with a reference can be only one that has none, so it chooses before those that can be either.
        fresh = [.. fresh.OrderBy(r => r.Reference is null)];
        Pair(row => left.Find(e => (e.Reference is null || row.Reference is null) && IsAlike(e, row) && e.AmountCents == row.AmountCents), (_, same) => alreadyHere.Add(same.Id));
        var coming = fresh.ToHashSet();
        entries.AddRange(rows.Where(coming.Contains));
        Pair(row => left.Find(e => IsAlike(e, row)), (row, like) => repeats.Add(new(row, like)));

        var price = held is { PriceMicros: { } micros, PricedOn: { } on } ? new PricePoint(on, micros, PriceSource.Typed) : null;
        long? reported = held?.UnitsE8 ?? (hasHoldings ? 0 : null);
        // A word that nobody has explained yet may be what makes up the difference.
        var before = unknown.Count + noAmount.Count == 0 && reported is { } units ? Earlier(held, units, asAt, [.. here, .. entries], splits) : null;
        if (before is not null) entries.Insert(0, before);

        entries = [.. entries.OrderBy(e => e.Date)];
        List<SecurityPriceEntity> priced = price is null || prices.Any(p => p.Date == price.Date) ? [.. prices] : [.. prices, new() { Date = price.Date, PriceMicros = price.Micros, Source = price.Source }];
        var book = new SecurityBook([.. here, .. entries], splits, priced);
        List<PricePoint> found = price is null ? [] : [price];
        // A reinvested dividend can be the first there is, and the book takes no price from one. What it was reinvested at is that day's, for want of another.
        if (entries.Count > 0 && book.Check() is { What: BookProblem.NoPrice } none && entries.Find(e => e.Kind == HoldingEntryKind.Reinvested && e.Date == none.On) is { } first)
        {
            var paid = new PricePoint(first.Date, Whole.Price(first.AmountCents, first.UnitsE8), PriceSource.Typed);
            found.Add(paid);
            book = new SecurityBook([.. here, .. entries], splits, [.. priced, new() { Date = paid.Date, PriceMicros = paid.Micros, Source = paid.Source }]);
        }

        return new(code, held?.Name ?? trades[0].Name, entries, before, alreadyHere, leftOut, unknown, noAmount, reported, book.Lines.Values.Sum(l => l.UnitsOn(asAt)), found,
            entries.Count == 0 ? null : book.Check()?.What)
        {
            Repeats = repeats, OwnedLater = entries.Count == 0 ? null : here.Where(e => e.Kind == HoldingEntryKind.AlreadyOwn && e.Date > entries[0].Date).Select(e => (DateOnly?)e.Date).Min(),
            // What is still left stands for no row, and isn't like one either.
            NotInReport = entries.Count == 0 || typed is null ? [] : [.. left.Where(e => typed.Contains(e.Id) && Movement.Choices.Contains(e.Kind) && ((e.Date >= firstTrade && e.Date <= asAt) || entries.Exists(n => IsNear(n, e))))],
            ChangesNewer = newest > asAt && entries.Sum(Change) != 0,
        };

        // Outside the report's time it has no reason to have one, unless one much like it comes in.
        static bool IsNear(HoldingEntryEntity one, HoldingEntryEntity other) => one.Kind == other.Kind && one.UnitsE8 == other.UnitsE8 && Math.Abs(one.Date.DayNumber - other.Date.DayNumber) <= DaysOff;

        void Pair(Func<HoldingEntryEntity, HoldingEntryEntity?> find, Action<HoldingEntryEntity, HoldingEntryEntity> found)
        {
            foreach (var row in fresh.ToList())
            {
                if (find(row) is not { } one) continue;
                left.Remove(one);
                fresh.Remove(row);
                found(row, one);
            }
        }
    }

    /// <summary>The trade as an entry; null when it doesn't say what was paid and has to.</summary>
    private static HoldingEntryEntity? Entry(ReportTrade trade, HoldingEntryKind kind)
    {
        var value = trade.ValueCents ?? (trade.PriceMicros is { } price ? Whole.Worth(trade.UnitsE8, price) : null);
        var (cents, brokerage, basis) = kind switch
        {
            HoldingEntryKind.Buy => (trade.SettledCents is > 0 and var paid ? paid : value + trade.BrokerageCents, trade.BrokerageCents, CostBasis.Exact),
            HoldingEntryKind.Sell => (trade.SettledCents is > 0 and var got ? got : value - trade.BrokerageCents, trade.BrokerageCents, CostBasis.Exact),
            HoldingEntryKind.Reinvested => (value is > 0 ? value : trade.SettledCents, 0, CostBasis.Exact),
            HoldingEntryKind.TransferIn => (value ?? 0, 0, value is > 0 ? CostBasis.Estimate : CostBasis.NotKnown),
            _ => (0, 0, CostBasis.Exact),
        };
        if (cents is null || (cents <= 0 && kind is HoldingEntryKind.Buy or HoldingEntryKind.Reinvested) || cents < 0 || (kind == HoldingEntryKind.Buy && brokerage > cents)) return null;
        return new() { Kind = kind, Date = trade.Date, UnitsE8 = trade.UnitsE8, AmountCents = cents.Value, BrokerageCents = brokerage, CostBasis = basis, Reference = trade.Reference };
    }

    /// <summary>The broker's reference says it, on the same day: some put the same one on everything.</summary>
    private static bool HasSameReference(HoldingEntryEntity entry, HoldingEntryEntity asked) =>
        entry.Reference is { } had && string.Equals(had, asked.Reference, StringComparison.OrdinalIgnoreCase) && (entry.Kind, entry.Date) == (asked.Kind, asked.Date);

    private static bool IsAlike(HoldingEntryEntity entry, HoldingEntryEntity asked) => (entry.Kind, entry.Date, entry.UnitsE8) == (asked.Kind, asked.Date, asked.UnitsE8);

    /// <summary>
    /// The units there must have been before the first entry for the report to hold what it does. With trades they came on the first one's day, which
    /// they are counted ahead of, and which has a price. Without any they came on the day of the report's price. Nothing is worked back past a correction: it says how
    /// many there were, whatever came before.
    /// </summary>
    private static HoldingEntryEntity? Earlier(ReportHolding? held, long reported, DateOnly asAt, IReadOnlyList<HoldingEntryEntity> all, IReadOnlyList<SecuritySplitEntity> splits)
    {
        var until = all.Where(e => e.Date <= asAt).OrderBy(e => e.Date).ToList();
        if (until.Exists(e => e.Kind == HoldingEntryKind.Correction)) return null;
        if (until.Count == 0)
        {
            if (reported <= 0 || held?.PricedOn is not { } priced || splits.Any(s => s.Date > priced && s.Date <= asAt)) return null;
            return Came(priced, reported, held.AverageMicros is { } average ? Whole.Worth(reported, average) : null);
        }

        // Sales of more than there was hide in a book that stops at none, so the units are counted by themselves.
        var first = until[0].Date;
        var missing = reported - until.Sum(Change);
        if (missing <= 0 || splits.Any(s => s.Date > first && s.Date <= asAt)) return null;
        return Came(first, missing, held?.AverageMicros is { } each ? CostBefore(Whole.Worth(reported, each), reported, until) : null);

        static HoldingEntryEntity Came(DateOnly day, long units, long? cents) => new()
        {
            Kind = HoldingEntryKind.AlreadyOwn, Date = day, UnitsE8 = units, AmountCents = cents is > 0 ? cents.Value : 0, CostBasis = cents is > 0 ? CostBasis.Estimate : CostBasis.NotKnown,
        };
    }

    private static long Change(HoldingEntryEntity entry) => entry.Kind switch
    {
        HoldingEntryKind.Sell or HoldingEntryKind.TransferOut => -entry.UnitsE8,
        HoldingEntryKind.Dividend => 0,
        _ => entry.UnitsE8,
    };

    /// <summary>What the first units cost, going back from what is left cost: a sale took its part of the cost, and a buy added its own. Null when that can't be told.</summary>
    private static long? CostBefore(long cents, long units, IReadOnlyList<HoldingEntryEntity> entries)
    {
        foreach (var entry in entries.Reverse())
        {
            if (Change(entry) is var change && change < 0)
            {
                if (units <= 0) return null; // everything was sold, and what it cost went with it
                cents = Whole.Part(cents, units - change, units);
            }
            else if (entry.CostBasis == CostBasis.NotKnown) return null;
            else if (change > 0) cents -= entry.AmountCents;
            units -= change;
        }

        return cents;
    }
}
