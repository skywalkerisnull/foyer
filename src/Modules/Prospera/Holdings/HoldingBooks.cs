using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Holdings;

/// <summary>The books of every security that some accounts have ever held, and what those accounts come to.</summary>
internal sealed class HoldingBooks(IReadOnlyDictionary<Guid, SecurityBook> books)
{
    private readonly ILookup<Guid, (Guid SecurityId, SecurityBook Book, HoldingLine Line)> byAccount =
        books.SelectMany(b => b.Value.Lines.Values.Select(l => (b.Key, b.Value, l))).ToLookup(x => x.l.AccountId);

    public static HoldingBooks None { get; } = new(new Dictionary<Guid, SecurityBook>());

    public IReadOnlyDictionary<Guid, SecurityBook> Books => books;

    /// <summary>What an account holds or has held.</summary>
    public IEnumerable<(Guid SecurityId, SecurityBook Book, HoldingLine Line)> In(Guid accountId) => byAccount[accountId];

    /// <summary>The first day that ended with units in the account, from which its holdings give its balance; null when none has. A dividend from before then changes no balance.</summary>
    public DateOnly? First(Guid accountId) => byAccount[accountId].Select(x => x.Line.FirstHeld).Min();

    /// <summary>What the account's holdings are worth at the end of a day, and the oldest price that is from, leaving out what no longer trades. Nothing held is worth nothing, at no date.</summary>
    public (long Cents, DateOnly? OldestPrice) On(Guid accountId, DateOnly day)
    {
        var (cents, oldest) = (0L, (DateOnly?)null);
        foreach (var (_, book, line) in byAccount[accountId])
        {
            if (line.UnitsOn(day) == 0 || book.PriceOn(day) is not { } price) continue;
            cents = checked(cents + book.WorthOn(line, day));
            var from = book.StoppedOn <= day ? day : price.Date;
            if (oldest is null || from < oldest) oldest = from;
        }

        return (cents, oldest);
    }

    /// <summary>The account's worth at the end of each day on which it may have changed, up to a day.</summary>
    public IReadOnlyList<(DateOnly Date, long Cents)> Days(Guid accountId, DateOnly to)
    {
        if (First(accountId) is not { } first) return [];
        var days = new SortedSet<DateOnly>();
        foreach (var (_, book, line) in byAccount[accountId])
        {
            days.UnionWith(line.Levels.Select(l => l.Date));
            // Before the first units came, and once none are left, a price changes nothing.
            days.UnionWith(book.Points.Select(p => p.Date).Where(d => line.UnitsOn(d) > 0));
        }

        return [.. days.Where(d => d >= first && d <= to).Select(d => (d, On(accountId, d).Cents))];
    }
}

internal static class HoldingBooksQuery
{
    /// <summary>Reads the books of every security these accounts have ever held, with the other accounts that hold them.</summary>
    /// <param name="db">Where from.</param>
    /// <param name="accountIds">The accounts.</param>
    /// <param name="onlyOn">When only one day's worth is wanted: the prices are then those the day needs.</param>
    /// <param name="ct">To stop.</param>
    public static async Task<HoldingBooks> HoldingBooksAsync(this ProsperaDbContext db, IReadOnlyCollection<Guid> accountIds, DateOnly? onlyOn, CancellationToken ct)
    {
        if (accountIds.Count == 0) return HoldingBooks.None;
        var ids = await db.HoldingEntries.Where(e => accountIds.Contains(e.AccountId) || (e.OtherAccountId != null && accountIds.Contains(e.OtherAccountId.Value)))
            .Select(e => e.SecurityId).Distinct().ToListAsync(ct);
        return new(await db.SecurityBooksAsync(ids, onlyOn, ct));
    }

    public static async Task<IReadOnlyDictionary<Guid, SecurityBook>> SecurityBooksAsync(this ProsperaDbContext db, IReadOnlyCollection<Guid> securityIds, DateOnly? onlyOn, CancellationToken ct)
    {
        if (securityIds.Count == 0) return new Dictionary<Guid, SecurityBook>();
        var entries = (await db.HoldingEntries.AsNoTracking().Where(e => securityIds.Contains(e.SecurityId)).ToListAsync(ct)).ToLookup(e => e.SecurityId);
        var splits = (await db.SecuritySplits.AsNoTracking().Where(s => securityIds.Contains(s.SecurityId)).ToListAsync(ct)).ToLookup(s => s.SecurityId);
        var wanted = db.SecurityPrices.AsNoTracking().Where(p => securityIds.Contains(p.SecurityId));
        if (onlyOn is { } day)
        {
            // Each one's last day in one pass, and not looked up again for each price.
            var last = db.SecurityPrices.Where(p => securityIds.Contains(p.SecurityId) && p.Date <= day).GroupBy(p => p.SecurityId).Select(g => new { SecurityId = g.Key, Date = g.Max(p => p.Date) });
            wanted = wanted.Join(last, p => new { p.SecurityId, p.Date }, l => new { l.SecurityId, l.Date }, (p, _) => p);
        }

        var prices = (await wanted.ToListAsync(ct)).ToLookup(p => p.SecurityId);
        var stopped = await db.Securities.Where(s => securityIds.Contains(s.Id) && s.NoLongerTradesFrom != null).ToDictionaryAsync(s => s.Id, s => s.NoLongerTradesFrom, ct);
        return securityIds.ToDictionary(id => id, id => new SecurityBook(entries[id], splits[id], prices[id]) { StoppedOn = stopped.GetValueOrDefault(id) });
    }
}
