using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>Reads what <see cref="TransferMatcher"/> suggests transfers from.</summary>
internal static class TransferCandidates
{
    /// <summary>
    /// Transactions in open accounts that aren't transfers or split, with the opposite amount close enough in date; TransferMatcher
    /// checks the rest. It is one pass over the rows in order of size and date, without a join: after a large import
    /// PostgreSQL has no statistics yet, and would compare every row with every other.
    /// </summary>
    public static Task<List<Candidate>> FreeAsync(ProsperaDbContext db, CancellationToken ct) => db.Database.SqlQuery<Candidate>($"""
        SELECT id AS "Id", account_id AS "AccountId", date AS "Date", amount_cents AS "AmountCents"
        FROM (
            SELECT id, account_id, date, amount_cents, min(amount_cents) OVER near AS lowest, max(amount_cents) OVER near AS highest
            FROM transactions
            WHERE transfer_id IS NULL AND transfer_account_id IS NULL AND NOT is_split AND amount_cents <> 0
                AND account_id <> ALL (ARRAY(SELECT id FROM accounts WHERE closed_on IS NOT NULL))
            WINDOW near AS (PARTITION BY abs(amount_cents) ORDER BY date
                RANGE BETWEEN make_interval(days => {TransferMatcher.MaxDaysApart}) PRECEDING AND make_interval(days => {TransferMatcher.MaxDaysApart}) FOLLOWING)
        ) free
        WHERE lowest < 0 AND highest > 0
        """).ToListAsync(ct);
}
