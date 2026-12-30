using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>Reads what <see cref="TransferMatcher"/> suggests transfers from. The context's filters don't reach SQL of its own, so each statement here leaves out what a narrowed one doesn't see.</summary>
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
            WHERE (transfer_id IS NULL OR EXISTS (SELECT 1 FROM transactions o WHERE o.transfer_id = t.transfer_id AND o.id <> t.id AND o.account_id = t.account_id))
                AND transfer_account_id IS NULL AND NOT is_split AND amount_cents <> 0
                AND ({!db.IsNarrowed} OR account_id = ANY ({db.Seen.Accounts.ToArray()}))
                AND account_id <> ALL (ARRAY(SELECT id FROM accounts WHERE closed_on IS NOT NULL))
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
    public static Task<List<Suggestion>> WaitingAsync(ProsperaDbContext db, TransferRules rules, CancellationToken ct) => db.Database.SqlQuery<Suggestion>($"""
        SELECT CASE WHEN w.amount_cents < 0 THEN w.id ELSE t.id END AS "OutId", CASE WHEN w.amount_cents < 0 THEN t.id ELSE w.id END AS "InId",
            false AS "Unambiguous", t.linked_by = 'Undone' AS "Undone", t.categorised_by = 'Person' AS "Sorted"
        FROM transactions w
        JOIN transactions t ON t.amount_cents = -w.amount_cents AND t.account_id <> w.account_id
            AND t.date BETWEEN w.date - {rules.WaitingDays} AND w.date + {rules.WaitingDays}
            AND (t.account_id = w.transfer_account_id
                OR w.linked_by = 'Prospera' AND t.date BETWEEN w.date - {rules.DaysApart} AND w.date + {rules.DaysApart})
        JOIN accounts a ON a.id = t.account_id AND a.closed_on IS NULL
        JOIN accounts own ON own.id = w.account_id AND own.closed_on IS NULL
        WHERE (t.transfer_id IS NULL OR EXISTS (SELECT 1 FROM transactions o WHERE o.transfer_id = t.transfer_id AND o.id <> t.id AND o.account_id = t.account_id))
            AND t.transfer_account_id IS NULL AND NOT t.is_split AND w.amount_cents <> 0
            AND w.transfer_id IS NULL AND w.transfer_account_id IS NOT NULL
            AND ({!db.IsNarrowed} OR (w.account_id = ANY ({db.Seen.Accounts.ToArray()}) AND t.account_id = ANY ({db.Seen.Accounts.ToArray()})))
        ORDER BY w.date DESC, w.id, t.id
        """).ToListAsync(ct);
}
