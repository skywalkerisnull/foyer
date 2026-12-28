using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Transactions;

/// <summary>A transaction that isn't a transfer yet, or waits for its other side.</summary>
internal sealed record OpenSide(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string MatchText);

/// <summary>One that would usually have been marked as waiting for its other side in <paramref name="Other"/>.</summary>
internal sealed record Unmarked(OpenSide Row, Guid Other);

/// <summary>
/// What Prospera may usually have linked or marked, and left to a person because the home chose other values. A usual link or mark also holds back other things: what could be the other side of it,
/// words that differ from how it was written, and what a payment to the same card was for. Those have to be held back all the same. It is more than would usually be linked, never less, as what was
/// there when each came isn't known any more. In a home that chose nothing there is none.
/// </summary>
internal sealed record LeftOpen(IReadOnlyList<Unmarked> Unmarked, IReadOnlyList<(OpenSide Out, OpenSide In)> Pairs, TransferRules Wide)
{
    public static async Task<LeftOpen> ReadAsync(ProsperaDbContext db, RecurringOccurrences occurrences, HomeChoices home, CancellationToken ct)
    {
        var (rules, payments) = (TransferRules.ByItself(home), PaymentMatch.ByItself(home));
        if (rules.Each.Count + payments.Each.Count == 2) return new([], [], rules.Wide);
        var items = (await occurrences.ItemsAsync(ct)).Where(i => i is { Kind: RecurringKind.Transfer, OtherAccountId: not null }).ToList();
        var free = db.Transactions.AsNoTracking().Where(t => t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.AmountCents != 0 && t.LinkedBy != LinkSource.Undone);
        var worded = items.Count == 0 ? [] : await free
            .Where(t => (t.CategoryId == null || t.CategorisedBy == CategorySource.Bank)
                && db.RecurringItems.Any(i => i.Kind == RecurringKind.Transfer && (i.AccountId == t.AccountId || i.OtherAccountId == t.AccountId) && t.MatchText.Contains(i.MatchText)))
            .Select(t => new OpenSide(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct);
        var unmarked = worded.Select(row => (Row: row, Item: items.Find(i => CouldPay(i, row, payments.Usual)))).Where(u => u.Item is not null)
            .Select(u => new Unmarked(u.Row, u.Item!.AccountId == u.Row.AccountId ? u.Item.OtherAccountId!.Value : u.Item.AccountId)).ToList();

        // What a person undid or sorted is never linked by itself.
        var suggested = (await TransferCandidates.SuggestAsync(db, rules.Wide, ct)).Where(s => s.IsOpen).ToList();
        var ids = suggested.SelectMany(s => new[] { s.OutId, s.InId }).ToHashSet().ToArray();
        var sides = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new OpenSide(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToDictionaryAsync(t => t.Id, ct);
        var pairs = suggested.Where(s => sides.ContainsKey(s.OutId) && sides.ContainsKey(s.InId)).Select(s => (Out: sides[s.OutId], In: sides[s.InId])).ToList();
        if (unmarked.Count > 0)
        {
            var amounts = unmarked.Select(u => -u.Row.AmountCents).Distinct().ToArray();
            var (from, to) = (unmarked.Min(u => u.Row.Date).AddDays(-rules.Wide.WaitingDays), unmarked.Max(u => u.Row.Date).AddDays(rules.Wide.WaitingDays));
            var came = (await free.Where(t => amounts.Contains(t.AmountCents) && t.Date >= from && t.Date <= to)
                .Select(t => new OpenSide(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct)).ToLookup(t => t.AmountCents);
            pairs.AddRange(unmarked.SelectMany(u => came[-u.Row.AmountCents].Where(t => Fits(u, t.Id, t.AccountId, t.Date, t.AmountCents, rules.Wide)).Select(t => u.Row.AmountCents < 0 ? (u.Row, t) : (t, u.Row))));
        }

        return new(unmarked, [.. pairs.DistinctBy(p => (p.Out.Id, p.In.Id))], rules.Wide);
    }

    /// <summary>What has come for each that would usually wait, by some rules: from the account it waits for, and close by from any other, as the mark may be wrong.</summary>
    public IEnumerable<(OpenSide Waits, Guid Other, OpenSide Came)> CameFor(TransferRules rules) => Unmarked.SelectMany(u => Pairs
        .Where(p => p.Out.Id == u.Row.Id || p.In.Id == u.Row.Id).Select(p => p.Out.Id == u.Row.Id ? p.In : p.Out)
        .Where(t => Fits(u, t.Id, t.AccountId, t.Date, t.AmountCents, rules)).Select(t => (u.Row, u.Other, t)));

    /// <summary>
    /// Whether a transaction is what one of those could be waiting for, other than the one it would be linked to; or is one itself, and would be linked to another account than it waits for.
    /// </summary>
    public bool Holds(TransactionEntity row, TransactionEntity? mate) =>
        Unmarked.Any(u => u.Row.Id == row.Id ? mate is not null && mate.AccountId != u.Other : u.Row.Id != mate?.Id && Fits(u, row.Id, row.AccountId, row.Date, row.AmountCents, Wide));

    private static bool Fits(Unmarked u, Guid id, Guid accountId, DateOnly date, long cents, TransferRules rules) =>
        u.Row.Id != id && u.Row.AccountId != accountId && u.Row.AmountCents == -cents
        && Math.Abs(u.Row.Date.DayNumber - date.DayNumber) <= (u.Other == accountId ? rules.WaitingDays : rules.DaysApart);

    /// <summary>Whether a recurring transfer has a date near enough that this could have paid it, whatever else could.</summary>
    private static bool CouldPay(RecurringItemEntity item, OpenSide row, PaymentMatch match)
    {
        if (item.AccountId != row.AccountId && item.OtherAccountId != row.AccountId) return false;
        var sign = item.AccountId == row.AccountId ? 1 : -1;
        return item.Schedule.Between(row.Date.AddDays(-match.DaysAfter), row.Date.AddDays(match.EarliestDays)).Any(due =>
            RecurringOccurrences.ToDue(item, due) is var one && row.Date.DayNumber >= due.DayNumber - match.Before(one)
            && OccurrenceMatcher.Recognises(one with { AccountId = row.AccountId, OtherAccountId = null, PlannedCents = sign * one.PlannedCents }, new(row.Id, row.AccountId, row.Date, row.AmountCents, row.MatchText), match));
    }
}
