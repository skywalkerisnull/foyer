using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>Reads what <see cref="TransferMatcher"/> suggests transfers from. The context's filters don't reach SQL of its own, so the statement here leaves out what a narrowed one doesn't see.</summary>
internal static class TransferCandidates
{
    /// <summary>
    /// Transactions in open accounts that aren't transfers or split, with the opposite amount close enough in date; TransferMatcher
    /// checks the rest. What was zeroed out as gone straight through one is among them. It is one pass over the rows in order of size and date, without a join: after a large import
    /// PostgreSQL has no statistics yet, and would compare every row with every other.
    /// </summary>
    public static Task<List<Candidate>> FreeAsync(ProsperaDbContext db, int daysApart, CancellationToken ct) => db.Database.SqlQuery<Candidate>($"""
        SELECT id AS "Id", account_id AS "AccountId", date AS "Date", amount_cents AS "AmountCents",
            linked_by = 'Undone' AS "Undone", categorised_by = 'Person' AS "Sorted", transfer_id IS NOT NULL AS "Passed", transfer_id IS NOT NULL AND linked_by <> 'Prospera' AS "PassedByPerson"
        FROM (
            SELECT id, account_id, date, amount_cents, linked_by, categorised_by, transfer_id, min(amount_cents) OVER near AS lowest, max(amount_cents) OVER near AS highest
            FROM transactions t
            WHERE household_id = {CurrentHome.Id} AND (transfer_id IS NULL OR EXISTS (SELECT 1 FROM transactions o WHERE o.household_id = {CurrentHome.Id} AND o.transfer_id = t.transfer_id AND o.id <> t.id AND o.account_id = t.account_id))
                AND transfer_account_id IS NULL AND NOT is_split AND amount_cents <> 0
                AND ({!db.IsNarrowed} OR account_id = ANY ({db.Seen.Accounts.ToArray()}))
                AND account_id <> ALL (ARRAY(SELECT id FROM accounts WHERE household_id = {CurrentHome.Id} AND closed_on IS NOT NULL))
            WINDOW near AS (PARTITION BY abs(amount_cents) ORDER BY date
                RANGE BETWEEN make_interval(days => {daysApart}) PRECEDING AND make_interval(days => {daysApart}) FOLLOWING)
        ) free
        WHERE lowest < 0 AND highest > 0
        """).ToListAsync(ct);

    /// <summary>Every pair that looks like a transfer and isn't linked, those with a side that is waiting included.</summary>
    public static async Task<IReadOnlyList<Suggestion>> SuggestAsync(ProsperaDbContext db, TransferRules rules, CancellationToken ct) =>
        [.. TransferMatcher.Suggest(await FreeAsync(db, rules.RivalDays, ct), rules.DaysApart, rules.RivalDays), .. await WaitingAsync(db, rules, ct)];

    /// <summary>
    /// What has arrived for a side that is waiting for it and wasn't linked by itself, for a person to confirm. Never clear. For a
    /// side Prospera marked, also what any other account has close by: the mark may be wrong.
    /// </summary>
    /// <remarks>
    /// The few that wait are read first, and then what has their amounts turned round, as values. Asked for in one question, each payment's amount would be worked out and compared with every other's: 13 seconds with 31
    /// homes in the tables.
    /// </remarks>
    public static async Task<List<Suggestion>> WaitingAsync(ProsperaDbContext db, TransferRules rules, CancellationToken ct)
    {
        var waiting = await db.Transactions.Where(w => w.TransferId == null && w.TransferAccountId != null && w.AmountCents != 0 && db.Accounts.Any(a => a.Id == w.AccountId && a.ClosedOn == null))
            .Select(w => new { w.Id, w.AccountId, w.Date, w.AmountCents, w.TransferAccountId, ByProspera = w.LinkedBy == LinkSource.Prospera }).ToListAsync(ct);
        if (waiting.Count == 0) return [];
        var (amounts, from, to) = (waiting.Select(w => -w.AmountCents).Distinct().ToArray(), waiting.Min(w => w.Date).AddDays(-rules.WaitingDays), waiting.Max(w => w.Date).AddDays(rules.WaitingDays));
        var near = (await db.Transactions.Where(t => t.TransferAccountId == null && amounts.Contains(t.AmountCents) && t.Date >= from && t.Date <= to && !t.IsSplit
                && (t.TransferId == null || db.Transactions.Any(o => o.TransferId == t.TransferId && o.Id != t.Id && o.AccountId == t.AccountId)) && db.Accounts.Any(a => a.Id == t.AccountId && a.ClosedOn == null))
            .Select(t => new { t.Id, t.AccountId, t.Date, t.AmountCents, Undone = t.LinkedBy == LinkSource.Undone, Sorted = t.CategorisedBy == CategorySource.Person }).ToListAsync(ct)).ToLookup(t => t.AmountCents);
        return
        [
            .. from w in waiting
               from t in near[-w.AmountCents]
               let apart = Math.Abs(t.Date.DayNumber - w.Date.DayNumber)
               where t.AccountId != w.AccountId && apart <= rules.WaitingDays && (t.AccountId == w.TransferAccountId || (w.ByProspera && apart <= rules.DaysApart))
               orderby w.Date descending, w.Id, t.Id
               select new Suggestion(w.AmountCents < 0 ? w.Id : t.Id, w.AmountCents < 0 ? t.Id : w.Id, false, t.Undone, t.Sorted),
        ];
    }
}
