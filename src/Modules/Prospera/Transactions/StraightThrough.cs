using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Transactions;

/// <summary>
/// Money that came into an account and went straight out of it again: a transfer whose two transactions are on one account. So it is left out of whatever leaves transfers out, and comes to nothing.
/// What reads the account at a transfer's other end asks here first, as there is none.
/// </summary>
internal static class StraightThrough
{
    /// <summary>Whether a transfer's two sides, on these accounts, are one that passed straight through.</summary>
    public static bool Is(Guid accountId, Guid? otherAccountId) => accountId == otherAccountId;

    /// <summary>Those of these transactions that are either side of one.</summary>
    public static IQueryable<TransactionEntity> ThatWentStraightThrough(this IQueryable<TransactionEntity> rows, ProsperaDbContext db) =>
        rows.Where(t => t.TransferId != null && db.Transactions.Any(o => o.TransferId == t.TransferId && o.Id != t.Id && o.AccountId == t.AccountId));

    /// <summary>The others.</summary>
    public static IQueryable<TransactionEntity> WithoutStraightThrough(this IQueryable<TransactionEntity> rows, ProsperaDbContext db) =>
        rows.Where(t => t.TransferId == null || !db.Transactions.Any(o => o.TransferId == t.TransferId && o.Id != t.Id && o.AccountId == t.AccountId));

    /// <summary>
    /// The suggestions as they are asked about: where what came in and what went out of a pair that was zeroed out each have the one other side that fits, both are one question, as the money came from
    /// one account and went on to another. The others are as they were.
    /// </summary>
    /// <param name="suggestions">What looks like a transfer, those with a side that was zeroed out among them.</param>
    /// <param name="zeroedOut">What went out of each such pair, with what came in.</param>
    public static IReadOnlyList<(Suggestion One, Suggestion? Onward)> Joined(IReadOnlyList<Suggestion> suggestions, IReadOnlyDictionary<Guid, Guid> zeroedOut)
    {
        var (byOut, byIn) = (suggestions.ToLookup(s => s.OutId), suggestions.ToLookup(s => s.InId));
        var onward = zeroedOut.Where(p => byIn[p.Value].Count() == 1 && byOut[p.Key].Count() == 1)
            .Select(p => (Came: byIn[p.Value].Single(), Went: byOut[p.Key].Single())).Where(p => !p.Came.Undone && !p.Went.Undone).ToDictionary(p => p.Came, p => p.Went);
        var said = onward.Values.ToHashSet();
        return [.. suggestions.Where(s => !said.Contains(s)).Select(s => (s, onward.GetValueOrDefault(s)))];
    }

    /// <summary>
    /// The transactions that may be the other side of what was zeroed out, on another account, with the account that is on. They came later, or it wouldn't have been: they are to be asked about, and
    /// until then count as what they are. One that a person gave a category has been answered.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> MayBelongToAsync(ProsperaDbContext db, IReadOnlyCollection<Guid> among, int daysApart, CancellationToken ct) =>
        (await (from passed in db.Transactions.ThatWentStraightThrough(db)
                from came in db.Transactions.Where(c => among.Contains(c.Id) && c.AmountCents == -passed.AmountCents && c.AccountId != passed.AccountId && c.TransferId == null && c.TransferAccountId == null && !c.IsSplit
                    && c.CategorisedBy != CategorySource.Person && c.LinkedBy != LinkSource.Undone && c.Date >= passed.Date.AddDays(-daysApart) && c.Date <= passed.Date.AddDays(daysApart))
                where !db.Accounts.Any(a => a.ClosedOn != null && (a.Id == came.AccountId || a.Id == passed.AccountId))
                select new { came.Id, On = passed.AccountId }).ToListAsync(ct)).GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.Min(f => f.On));
}

/// <summary>An amount, either way, that came into an account and left it again.</summary>
internal sealed record ThroughAmount(Guid AccountId, long Cents);

/// <summary>Reads what <see cref="StraightThroughMatcher"/> judges, and which of it is something else already.</summary>
public sealed class StraightThroughFinder(ProsperaDbContext db, RecurringOccurrences occurrences, HomeChoices home)
{
    /// <summary>Every pair that isn't made yet, with the transactions of each: the certain ones first.</summary>
    internal async Task<IReadOnlyList<ThroughPair>> FindAsync(CancellationToken ct)
    {
        var daysApart = home.Get(ProsperaSettings.ThroughApart);
        var accounts = (await db.Accounts.AsNoTracking().Where(a => a.ClosedOn == null && a.Source == BalanceSource.Transactions).Select(a => new { a.Id, a.Kind }).ToListAsync(ct))
            .Where(a => a.Kind.HoldsCash()).Select(a => a.Id).ToArray();
        if (accounts.Length == 0) return [];
        // The amounts first, in one pass over what is free: there are few that came in and left again.
        var near = await db.Database.SqlQuery<ThroughAmount>($"""
            SELECT DISTINCT account_id AS "AccountId", abs(amount_cents) AS "Cents"
            FROM (
                SELECT account_id, amount_cents, min(amount_cents) OVER near AS lowest, max(amount_cents) OVER near AS highest
                FROM transactions
                WHERE transfer_id IS NULL AND transfer_account_id IS NULL AND NOT is_split AND amount_cents <> 0 AND categorised_by IN ('None', 'Bank') AND account_id = ANY ({accounts})
                WINDOW near AS (PARTITION BY account_id, abs(amount_cents) ORDER BY date
                    RANGE BETWEEN make_interval(days => {daysApart}) PRECEDING AND make_interval(days => {daysApart}) FOLLOWING)
            ) free
            WHERE lowest < 0 AND highest > 0
            """).ToListAsync(ct);
        if (near.Count == 0) return [];
        var (on, amounts, wanted) = (near.Select(n => n.AccountId).Distinct().ToArray(), near.SelectMany(n => new[] { n.Cents, -n.Cents }).Distinct().ToArray(), near.ToHashSet());
        var rows = (await db.Transactions.AsNoTracking().Where(t => on.Contains(t.AccountId) && amounts.Contains(t.AmountCents)).ToListAsync(ct))
            .Where(t => wanted.Contains(new(t.AccountId, Math.Abs(t.AmountCents)))).ToList();
        var words = new StraightThroughWords(await db.Transactions.Where(t => on.Contains(t.AccountId) && t.AmountCents > 0).Select(t => t.Description).Distinct().ToListAsync(ct));
        var taken = await TakenAsync(rows, words, ct);
        var regular = await RegularAsync(ct);
        return StraightThroughMatcher.Find(
            [.. rows.Select(t => new ThroughRow(t.Id, t.AccountId, t.Date, t.AmountCents, t.Description,
                taken.Contains(t.Id) ? ThroughHold.Taken : t.LinkedBy == LinkSource.Undone ? ThroughHold.Undone : ThroughHold.None,
                t.AmountCents > 0 && IsRegular(regular, t)))],
            words, daysApart, await ConfirmedAsync(on, words, regular, ct));
    }

    /// <summary>Those that are something else already, or that someone has said something about.</summary>
    private async Task<HashSet<Guid>> TakenAsync(IReadOnlyList<TransactionEntity> rows, StraightThroughWords words, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToArray();
        var taken = rows.Where(r => r.IsTransfer || r.IsSplit || PaymentLinker.IsSorted(r) || r.ForChosenBy != ForSource.None || r.SettledBy is not null).Select(r => r.Id).ToHashSet();
        // The bank's word can say whom it was for as well, and then zeroing it out would change what the budgets owe each other.
        var theirs = (await db.Categories.Where(c => c.ForBudgetId != null).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        taken.UnionWith(rows.Where(r => r.CategoryId is { } id && theirs.Contains(id)).Select(r => r.Id));
        taken.UnionWith(await db.PaymentAnswers.Where(a => ids.Contains(a.TransactionId)).Select(a => a.TransactionId).ToListAsync(ct));
        taken.UnionWith(await PayingAsync(ids, rows.Min(r => r.Date), rows.Max(r => r.Date), ct));
        // The real transfer wins: what fits another account is never zeroed out, on either side. One that a person gave a category is no transfer.
        var rules = TransferRules.Of(home);
        var free = await TransferCandidates.FreeAsync(db, rules.RivalDays, ct);
        var sorted = free.Where(c => c.Sorted).Select(c => c.Id).ToHashSet();
        taken.UnionWith(TransferMatcher.Suggest(free, rules.RivalDays).Where(s => !s.Undone && !sorted.Contains(s.OutId) && !sorted.Contains(s.InId)).SelectMany(s => new[] { s.OutId, s.InId }));
        // A side that someone marked on another account waits for this one.
        taken.UnionWith((await TransferCandidates.WaitingAsync(db, rules, ct)).Where(s => !s.Undone).SelectMany(s => new[] { s.OutId, s.InId }));
        // Who sent it is a person when the bank shows the name. Without one it may be a shop's money back.
        var unnamed = rows.Where(r => r.AmountCents > 0 && !taken.Contains(r.Id) && words.SenderOf(r.Description) is null);
        taken.UnionWith(await RefundDoubt.MayBeRefundsAsync(db, unnamed, await LearntTransfers.WordsAsync(db, ct), ct, isBought: text => StraightThroughWords.Of(text) != Leaving.Sent));
        return taken;
    }

    /// <summary>The income that comes regularly: where, what it says, and from how much on. Someone whose contribution is income also passes small amounts on, so half of what usually comes is the least.</summary>
    private async Task<IReadOnlyList<RegularIncome>> RegularAsync(CancellationToken ct) =>
        await db.RecurringItems.AsNoTracking().Where(i => i.Kind == RecurringKind.Income && i.MatchText != "").Select(i => new RegularIncome(i.AccountId, i.MatchText, i.Amounts.Min(a => a.AmountCents) / 2)).ToListAsync(ct);

    private static bool IsRegular(IReadOnlyList<RegularIncome> regular, TransactionEntity row) =>
        regular.Any(r => r.AccountId == row.AccountId && row.AmountCents >= r.FromCents && row.MatchText.Contains(r.Text, StringComparison.Ordinal));

    private sealed record RegularIncome(Guid AccountId, string Text, long FromCents);

    /// <summary>Those of some transactions that pay something recurring.</summary>
    internal async Task<HashSet<Guid>> PayingAsync(IReadOnlyCollection<Guid> ids, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var paying = (await db.RecurringExceptions.Where(x => x.TransactionId != null && ids.Contains(x.TransactionId.Value)).Select(x => x.TransactionId!.Value).ToListAsync(ct)).ToHashSet();
        if (!await db.RecurringItems.AnyAsync(ct)) return paying;
        var match = occurrences.Match;
        var reach = match.EarliestDays + match.DaysAfter;
        foreach (var (_, occurrence) in await occurrences.EnteredBetweenAsync(first.AddDays(-reach), last.AddDays(reach), ct))
        {
            if (occurrence.State == OccurrenceState.Paid) paying.UnionWith(new[] { occurrence.TransactionId, occurrence.Other?.Id }.OfType<Guid>().Where(ids.Contains));
        }

        return paying;
    }

    /// <summary>Prospera's own pairs of any of these amounts that turn out to be regular, by what came in.</summary>
    internal async Task<IReadOnlyList<Guid>> CameAgainAsync(IReadOnlyCollection<TransactionEntity> added, CancellationToken ct)
    {
        var (accounts, amounts) = (added.Select(t => t.AccountId).Distinct().ToArray(), added.SelectMany(t => new[] { t.AmountCents, -t.AmountCents }).Distinct().ToArray());
        var made = await (from came in db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && amounts.Contains(t.AmountCents) && t.AmountCents > 0 && t.TransferId != null && t.LinkedBy == LinkSource.Prospera)
                          join left in db.Transactions on came.TransferId equals left.TransferId
                          where left.Id != came.Id && left.AccountId == came.AccountId
                          select new { came.Id, OutId = left.Id }).ToListAsync(ct);
        if (made.Count == 0) return [];
        var rows = await db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && amounts.Contains(t.AmountCents)).Select(t => new ThroughRow(t.Id, t.AccountId, t.Date, t.AmountCents, "", ThroughHold.None, false)).ToListAsync(ct);
        return [.. StraightThroughMatcher.CameAgain(rows, [.. made.Select(m => new ThroughPair(m.OutId, m.Id, ThroughDoubt.None))]).Select(p => p.InId)];
    }

    /// <summary>When a person last confirmed one from each sender, but for pay: an employer passes nothing on. Prospera's own say nothing, and as many undone as confirmed take it back.</summary>
    private async Task<IReadOnlyDictionary<(Guid AccountId, string Sender), DateOnly>> ConfirmedAsync(
        Guid[] accounts, StraightThroughWords words, IReadOnlyList<RegularIncome> regular, CancellationToken ct)
    {
        var came = db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.AmountCents > 0);
        var said = (await came.ThatWentStraightThrough(db).Where(t => t.LinkedBy == LinkSource.Person).ToListAsync(ct)).Where(t => !StraightThroughWords.SaysPay(t.Description) && !IsRegular(regular, t)).ToList();
        if (said.Count == 0) return new Dictionary<(Guid, string), DateOnly>();
        var undone = (await came.Where(t => t.LinkedBy == LinkSource.Undone).Select(t => new { t.AccountId, t.Description }).ToListAsync(ct)).CountBy(t => (t.AccountId, words.SenderOf(t.Description))).ToDictionary();
        return said.Select(t => (t.AccountId, Sender: words.SenderOf(t.Description), t.Date)).Where(t => t.Sender is not null).GroupBy(t => (t.AccountId, Sender: t.Sender!))
            .Where(g => g.Count() > undone.GetValueOrDefault((g.Key.AccountId, g.Key.Sender))).ToDictionary(g => g.Key, g => g.Max(t => t.Date));
    }
}
