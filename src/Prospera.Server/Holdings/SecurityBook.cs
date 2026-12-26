using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Holdings;

/// <summary>A price, on the date it was the close.</summary>
internal sealed record PricePoint(DateOnly Date, long Micros, PriceSource Source);

/// <summary>What an account holds of a security at the end of a day on which that changed.</summary>
/// <param name="CostCents">What the units cost, by average; null when that isn't known.</param>
/// <param name="Basis">How well the cost is known: as well as its worst known part.</param>
/// <param name="SoldGainCents">What sales have made so far; null when a cost they took wasn't known.</param>
internal sealed record HoldingLevel(DateOnly Date, long UnitsE8, long? CostCents, CostBasis Basis, long? SoldGainCents);

/// <summary>Which way something moved money or units, as the gain counts it.</summary>
internal enum FlowKind
{
    /// <summary>Money put in to buy units.</summary>
    PutIn,
    /// <summary>Money that a sale brought.</summary>
    TakenOut,
    /// <summary>A dividend in cash.</summary>
    PaidOut,
    /// <summary>A dividend in units: paid, and put back in.</summary>
    Reinvested,
    /// <summary>Units that came without being bought.</summary>
    Arrived,
    /// <summary>Units that went without being sold.</summary>
    Left,
}

/// <param name="Cents">The money. For units that arrived or left, what they cost; null when that isn't known.</param>
/// <param name="UnitsE8">The units that arrived or left.</param>
internal sealed record HoldingFlow(DateOnly Date, FlowKind Kind, long? Cents, long UnitsE8 = 0);

/// <summary>One security in one account: what its entries add up to.</summary>
internal sealed class HoldingLine(Guid accountId)
{
    internal readonly List<HoldingLevel> levels = [];
    internal readonly List<HoldingFlow> flows = [];

    public Guid AccountId { get; } = accountId;
    /// <summary>In order, one for each day that changed it.</summary>
    public IReadOnlyList<HoldingLevel> Levels => levels;
    public IReadOnlyList<HoldingFlow> Flows => flows;
    /// <summary>The first day with an entry.</summary>
    public DateOnly First { get; internal set; }
    /// <summary>The first day that ended with units held; null when none has.</summary>
    public DateOnly? FirstHeld => levels.FirstOrDefault(l => l.UnitsE8 > 0)?.Date;

    public HoldingLevel? On(DateOnly day)
    {
        var (low, high) = (0, levels.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (levels[middle].Date <= day) low = middle + 1;
            else high = middle;
        }

        return low == 0 ? null : levels[low - 1];
    }

    public long UnitsOn(DateOnly day) => On(day)?.UnitsE8 ?? 0;
}

/// <summary>Why entries can't be right.</summary>
internal enum BookProblem
{
    /// <summary>More units went than there were.</summary>
    TooFewUnits,
    /// <summary>A correction says units are held when none were.</summary>
    NothingToCorrect,
    /// <summary>Units are held on a day with no price on or before it.</summary>
    NoPrice,
    /// <summary>There are more units than can be kept, or they are worth more.</summary>
    TooLarge,
}

/// <summary>
/// Everything that happened to one security, in every account at once, because units move between accounts with their cost. It is worked out
/// from the entries, splits and prices each time, so correcting an old entry corrects every figure after it.
/// </summary>
/// <remarks>
/// Within a day a split comes first, then units that came, then transfers between accounts, then units that went, then corrections. Prices are
/// closes as they were, so one from before a split is worked into today's units when it is used.
/// </remarks>
internal sealed class SecurityBook
{
    private readonly Dictionary<Guid, HoldingLine> lines = [];
    private readonly Dictionary<Guid, Held> now = [];
    private readonly List<SecuritySplitEntity> splits;
    private readonly List<HoldingEntryEntity> inOrder;
    private readonly List<SecurityPriceEntity> entered;
    private readonly List<PricePoint> prices;
    private readonly Dictionary<Guid, long> corrected = [];

    public SecurityBook(IEnumerable<HoldingEntryEntity> entries, IEnumerable<SecuritySplitEntity> splits, IEnumerable<SecurityPriceEntity> prices)
    {
        inOrder = [.. entries.OrderBy(e => e.Date).ThenBy(e => Place(e)).ThenBy(e => e.Id)];
        entered = [.. prices];
        this.splits = [.. splits.OrderBy(s => s.Date)];
        this.prices = Prices(inOrder, entered);
        var next = 0;
        foreach (var entry in inOrder)
        {
            for (; next < this.splits.Count && this.splits[next].Date <= entry.Date; next++) Split(this.splits[next]);
            Enter(entry);
        }

        for (; next < this.splits.Count; next++) Split(this.splits[next]);
    }

    private (BookProblem What, DateOnly On)? problem;

    public IReadOnlyDictionary<Guid, HoldingLine> Lines => lines;
    /// <summary>The day it stopped trading; null while it still does. Its last price then stands, however old it is.</summary>
    public DateOnly? StoppedOn { get; init; }
    /// <summary>One for each day that has any, in order.</summary>
    public IReadOnlyList<PricePoint> Points => prices;
    public IReadOnlyList<SecuritySplitEntity> Splits => splits;

    /// <summary>How many units a correction added, below zero when it took some; zero for any other entry.</summary>
    public long CorrectedBy(Guid entryId) => corrected.GetValueOrDefault(entryId);

    /// <summary>The last price on or before a day, as it was then.</summary>
    public PricePoint? PriceOn(DateOnly day) => PlaceOn(day) is var at and >= 0 ? prices[at] : null;

    /// <summary>The price before the last one, for a day's change.</summary>
    public PricePoint? PriceBefore(DateOnly day) => PlaceOn(day) is var at and > 0 ? prices[at - 1] : null;

    /// <summary>What a price is for one unit as units are on a later day.</summary>
    public long PriceFor(PricePoint price, DateOnly day)
    {
        var since = Since(price.Date, day);
        return Whole.Divide(checked(price.Micros * since.Old), since.New);
    }

    /// <summary>What units held on a day come to at a price from then or before.</summary>
    public long Worth(long unitsE8, PricePoint price, DateOnly day) => unitsE8 == 0 ? 0 : Whole.Worth(unitsE8, price.Micros, Since(price.Date, day));

    /// <summary>What an account's holding was worth at the end of a day; zero when there was none.</summary>
    public long WorthOn(HoldingLine line, DateOnly day) => line.UnitsOn(day) is var units && units == 0 || PriceOn(day) is not { } price ? 0 : Worth(units, price, day);

    /// <summary>
    /// Holds prices up against the last one before each, as one for a unit on its day: a split between them is worked in. Far is more than double or less than
    /// half. What units cost, perhaps years ago, isn't something to compare with. Neither is one of these that is far itself, unless it is known to be right, so one
    /// slip in a list doesn't make the next line look wrong.
    /// </summary>
    /// <param name="asked">At most one for a day. They take the place of what was entered for those days.</param>
    public IReadOnlyDictionary<DateOnly, (PricePoint? Last, bool IsFar)> Compare(IReadOnlyCollection<(DateOnly Date, long Micros, bool IsRight)> asked)
    {
        var replaced = asked.Select(a => a.Date).ToHashSet();
        var known = Prices(inOrder, [.. entered.Where(p => !replaced.Contains(p.Date))]).Where(p => p.Source != PriceSource.Cost).ToList();
        var (next, last, compared) = (0, (PricePoint?)null, new Dictionary<DateOnly, (PricePoint?, bool)>());
        foreach (var (date, micros, isRight) in asked.OrderBy(a => a.Date))
        {
            for (; next < known.Count && known[next].Date <= date; next++) last = known[next];
            var was = last is null ? null : last with { Micros = PriceFor(last, date) };
            var isFar = was is not null && (micros > was.Micros * 2 || micros * 2 < was.Micros);
            compared[date] = (was, isFar);
            if (!isFar || isRight) last = new(date, micros, PriceSource.Typed);
        }

        return compared;
    }

    private int PlaceOn(DateOnly day)
    {
        var (low, high) = (0, prices.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (prices[middle].Date <= day) low = middle + 1;
            else high = middle;
        }

        return low - 1;
    }

    /// <summary>The splits after a price's day, up to another.</summary>
    private Ratio Since(DateOnly from, DateOnly to)
    {
        var ratio = Ratio.One;
        foreach (var split in splits)
        {
            if (split.Date > from && split.Date <= to) ratio = ratio.Then(split.NewUnits, split.OldUnits);
        }

        return ratio;
    }

    /// <summary>
    /// A person's price for a day, else what was paid or got in that day's trades. What units cost that came that day is used only while there is neither, that day or
    /// before: it may be from years ago, and would change what everyone's are worth.
    /// </summary>
    private static List<PricePoint> Prices(IReadOnlyList<HoldingEntryEntity> entries, IReadOnlyCollection<SecurityPriceEntity> entered)
    {
        var points = new SortedDictionary<DateOnly, PricePoint>();
        var known = entered.Count == 0 ? DateOnly.MaxValue : entered.Min(p => p.Date);
        foreach (var day in entries.GroupBy(e => e.Date))
        {
            var trades = day.Where(e => e.Kind is HoldingEntryKind.Buy or HoldingEntryKind.Sell).ToList();
            var source = trades.Count > 0 ? PriceSource.Trade : PriceSource.Cost;
            if (source == PriceSource.Cost && known <= day.Key) continue;
            if (source == PriceSource.Cost) trades = [.. day.Where(e => e.Kind is HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn && e.CostBasis != CostBasis.NotKnown)];
            var units = trades.Aggregate((Int128)0, (sum, e) => sum + e.UnitsE8);
            var cents = trades.Sum(e => checked(e.Kind == HoldingEntryKind.Sell ? e.AmountCents + e.BrokerageCents : e.AmountCents - e.BrokerageCents));
            if (units <= 0 || cents <= 0) continue;
            // Too small a part of a unit for its price to mean anything.
            if ((Int128)cents * Whole.Dollar * Whole.Unit / 100 / units > Whole.MostPrice) continue;
            points[day.Key] = new(day.Key, Whole.Divide((Int128)cents * Whole.Dollar * Whole.Unit / 100, units), source);
            if (source == PriceSource.Trade && day.Key < known) known = day.Key;
        }

        foreach (var price in entered) points[price.Date] = new(price.Date, price.PriceMicros, price.Source);
        return [.. points.Values];
    }

    private static int Place(HoldingEntryEntity entry) => entry.Kind switch
    {
        HoldingEntryKind.Sell or HoldingEntryKind.Dividend => 2,
        HoldingEntryKind.TransferOut => entry.OtherAccountId is null ? 2 : 1,
        HoldingEntryKind.Correction => 3,
        _ => 0,
    };

    /// <summary>What an account holds as the entries are gone through.</summary>
    private sealed class Held
    {
        public long Units, Cost, SoldGain;
        public bool CostKnown = true, SoldKnown = true;
        public CostBasis Basis = CostBasis.Exact;
    }

    private (HoldingLine Line, Held Held) Of(Guid account, DateOnly day)
    {
        if (!lines.TryGetValue(account, out var line)) (lines[account], now[account]) = (line = new HoldingLine(account) { First = day }, new Held());
        return (line, now[account]);
    }

    private void Split(SecuritySplitEntity split)
    {
        foreach (var (account, held) in now)
        {
            if (held.Units == 0) continue;
            held.Units = Whole.Divide((Int128)held.Units * split.NewUnits, split.OldUnits);
            Keep(lines[account], held, split.Date);
        }
    }

    private void Enter(HoldingEntryEntity entry)
    {
        var (line, held) = Of(entry.AccountId, entry.Date);
        switch (entry.Kind)
        {
            case HoldingEntryKind.Buy:
                Add(held, entry.UnitsE8, entry.AmountCents, CostBasis.Exact);
                line.flows.Add(new(entry.Date, FlowKind.PutIn, entry.AmountCents));
                break;
            case HoldingEntryKind.Reinvested:
                Add(held, entry.UnitsE8, entry.AmountCents, CostBasis.Exact);
                line.flows.Add(new(entry.Date, FlowKind.Reinvested, entry.AmountCents));
                break;
            case HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn:
                Add(held, entry.UnitsE8, entry.AmountCents, entry.CostBasis);
                line.flows.Add(new(entry.Date, FlowKind.Arrived, entry.CostBasis == CostBasis.NotKnown ? null : entry.AmountCents, entry.UnitsE8));
                break;
            case HoldingEntryKind.Dividend:
                line.flows.Add(new(entry.Date, FlowKind.PaidOut, entry.AmountCents));
                break;
            case HoldingEntryKind.Sell:
                var (cost, known, _) = Take(held, entry.UnitsE8, entry.Date);
                if (known) held.SoldGain = checked(held.SoldGain + entry.AmountCents - cost);
                else held.SoldKnown = false;
                line.flows.Add(new(entry.Date, FlowKind.TakenOut, entry.AmountCents));
                break;
            case HoldingEntryKind.TransferOut:
                var (carried, isKnown, basis) = Take(held, entry.UnitsE8, entry.Date);
                line.flows.Add(new(entry.Date, FlowKind.Left, isKnown ? carried : null, entry.UnitsE8));
                if (entry.OtherAccountId is { } other)
                {
                    var (there, theirs) = Of(other, entry.Date);
                    Add(theirs, entry.UnitsE8, carried, isKnown ? basis : CostBasis.NotKnown);
                    there.flows.Add(new(entry.Date, FlowKind.Arrived, isKnown ? carried : null, entry.UnitsE8));
                    Keep(there, theirs, entry.Date);
                }

                break;
            case HoldingEntryKind.Correction:
                // What the statement said stands, whatever is found out later about the days before it.
                if (held.Units == 0 && entry.UnitsE8 > 0) Note(BookProblem.NothingToCorrect, entry.Date);
                corrected[entry.Id] = entry.UnitsE8 - held.Units;
                held.Units = entry.UnitsE8;
                // With nothing left there is nothing for its cost to be of: it is what was lost.
                if (held.Units == 0) (held.SoldGain, held.Cost, held.SoldKnown) = (held.SoldGain - held.Cost, 0, held.SoldKnown && held.CostKnown);
                break;
            default:
                throw new InvalidOperationException("An entry has no kind.");
        }

        Keep(line, held, entry.Date);
    }

    private static void Add(Held held, long units, long cost, CostBasis basis)
    {
        // What came once everything had gone has a cost of its own.
        if (held.Units == 0) (held.Cost, held.CostKnown, held.Basis) = (0, true, CostBasis.Exact);
        held.Units = checked(held.Units + units);
        held.Cost = checked(held.Cost + cost);
        held.CostKnown &= basis != CostBasis.NotKnown;
        if (basis > held.Basis) held.Basis = basis;
    }

    /// <summary>Takes units with their part of the cost, by average.</summary>
    private (long Cost, bool Known, CostBasis Basis) Take(Held held, long units, DateOnly day)
    {
        if (units > held.Units)
        {
            Note(BookProblem.TooFewUnits, day);
            units = held.Units;
        }

        var cost = units == 0 ? 0 : Whole.Part(held.Cost, units, held.Units);
        held.Units -= units;
        held.Cost -= cost;
        return (cost, held.CostKnown, held.Basis);
    }

    private void Keep(HoldingLine line, Held held, DateOnly day)
    {
        if (held.Units > Whole.MostUnits) Note(BookProblem.TooLarge, day);
        var level = new HoldingLevel(day, held.Units, held.CostKnown ? held.Cost : null, held.Basis, held.SoldKnown ? held.SoldGain : null);
        if (line.levels.Count > 0 && line.levels[^1].Date == day) line.levels[^1] = level;
        else line.levels.Add(level);
    }

    /// <summary>
    /// The first thing wrong, and the day of it; null when all is well. Nothing is saved without asking. It needs every price: whether there is
    /// one whenever units are held, and whether what they come to can be kept.
    /// </summary>
    public (BookProblem What, DateOnly On)? Check()
    {
        foreach (var line in lines.Values)
        {
            if (line.levels.FirstOrDefault(l => l.UnitsE8 > 0) is { } first && PriceOn(first.Date) is null) Note(BookProblem.NoPrice, first.Date);
            foreach (var day in line.levels.Select(l => l.Date).Concat(prices.Select(p => p.Date)))
            {
                if (WorthOn(line, day) > Infrastructure.Fields.MaxCents) Note(BookProblem.TooLarge, day);
            }
        }

        return problem;
    }

    private void Note(BookProblem what, DateOnly day) => problem = problem is { } already && already.On <= day ? already : (what, day);
}
