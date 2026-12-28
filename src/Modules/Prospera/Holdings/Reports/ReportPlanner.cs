using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Holdings.Reports;

/// <summary>What a report would do to one security in one account.</summary>
/// <param name="Entries">What comes in, oldest first, without ids of their account and security.</param>
/// <param name="Before">Which of them stands for the units there were before the report's trades; null when none has to.</param>
/// <param name="AlreadyHere">Trades that are here already.</param>
/// <param name="LeftOut">Trades whose word a person left out.</param>
/// <param name="Unknown">The words that nobody has said the meaning of.</param>
/// <param name="NoAmount">Rows that don't say what was paid.</param>
/// <param name="ReportUnitsE8">What the report holds; null when it doesn't say.</param>
/// <param name="UnitsE8">What there would be here on that day.</param>
/// <param name="Prices">What the report says a unit was worth, and on which day.</param>
/// <param name="Problem">Why it can't come in as it is.</param>
internal sealed record SecurityPlan(
    string Code, string Name, IReadOnlyList<HoldingEntryEntity> Entries, HoldingEntryEntity? Before, int AlreadyHere, int LeftOut, IReadOnlyList<string> Unknown, IReadOnlyList<int> NoAmount,
    long? ReportUnitsE8, long UnitsE8, IReadOnlyList<PricePoint> Prices, BookProblem? Problem)
{
    /// <summary>How many more units there would be than the report has, or fewer; zero when they agree or it doesn't say.</summary>
    public long OutByE8 => ReportUnitsE8 is { } said ? UnitsE8 - said : 0;
}

/// <summary>Works out what a report adds to what is here, one security at a time. Changes nothing.</summary>
internal static class ReportPlanner
{
    /// <param name="held">What the report has of it; null when its holdings sheet doesn't.</param>
    /// <param name="hasHoldings">Whether the report has a sheet of holdings, so that one that isn't on it is held no more.</param>
    /// <param name="here">Every entry of the security in this account.</param>
    /// <param name="reportDay">The day the holdings are of, for when the report doesn't say.</param>
    public static SecurityPlan Plan(string code, ReportHolding? held, bool hasHoldings, IReadOnlyList<ReportTrade> trades, IReadOnlyDictionary<string, HoldingEntryKind> answers,
        IReadOnlyList<HoldingEntryEntity> here, IReadOnlyList<SecuritySplitEntity> splits, IReadOnlyList<SecurityPriceEntity> prices, DateOnly reportDay)
    {
        var (entries, unknown, noAmount, alreadyHere, leftOut) = (new List<HoldingEntryEntity>(), new List<string>(), new List<int>(), 0, 0);
        // Each entry here answers for one row, so two equal trades on a day stay two.
        var left = here.ToList();
        foreach (var trade in trades)
        {
            if (Movement.Of(trade.Movement, answers) is not { } kind)
            {
                if (!unknown.Contains(trade.Movement, StringComparer.OrdinalIgnoreCase)) unknown.Add(trade.Movement);
            }
            else if (kind == HoldingEntryKind.Unspecified) leftOut++;
            else if (Entry(trade, kind) is not { } entry) noAmount.Add(trade.Row);
            else if (left.Find(e => IsSame(e, entry)) is { } same)
            {
                left.Remove(same);
                alreadyHere++;
            }
            else entries.Add(entry);
        }

        var asAt = held?.PricedOn ?? reportDay;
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
            entries.Count == 0 ? null : book.Check()?.What);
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

    /// <summary>The broker's reference says it when both have one. Otherwise everything that matters has to be equal.</summary>
    private static bool IsSame(HoldingEntryEntity entry, HoldingEntryEntity asked) => entry.Reference is { } had && asked.Reference is { } has
        ? string.Equals(had, has, StringComparison.OrdinalIgnoreCase) && entry.Kind == asked.Kind
        : (entry.Kind, entry.Date, entry.UnitsE8, entry.AmountCents) == (asked.Kind, asked.Date, asked.UnitsE8, asked.AmountCents);

    /// <summary>
    /// The units there must have been before the first entry for the report to hold what it does. With trades they came on the first one's day, which
    /// they are counted ahead of, and which has a price.
    /// </summary>
    private static HoldingEntryEntity? Earlier(ReportHolding? held, long reported, DateOnly asAt, IReadOnlyList<HoldingEntryEntity> all, IReadOnlyList<SecuritySplitEntity> splits)
    {
        var until = all.Where(e => e.Date <= asAt).OrderBy(e => e.Date).ToList();
        var missing = reported - new SecurityBook(until, splits, []).Lines.Values.Sum(l => l.UnitsOn(asAt));
        if (until.Count == 0)
        {
            if (reported <= 0 || held?.PricedOn is null) return null;
            return Came(asAt, reported, held.AverageMicros is { } average ? Whole.Worth(reported, average) : null);
        }

        // Sales of more than there was hide in a book that stops at none, so the units are counted by themselves.
        var first = until[0].Date;
        var after = splits.Any(s => s.Date > first && s.Date <= asAt);
        if (!after && until.All(e => e.Kind != HoldingEntryKind.Correction)) missing = reported - until.Sum(Change);
        if (missing <= 0 || after) return null;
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
