using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>
/// Whether money that came in looks like a refund and not a payment. Its amount and date can be a payment's all the same, so what looks
/// like one is only ever linked by a person.
/// </summary>
internal static partial class RefundDoubt
{
    /// <summary>A word shorter than this says nothing about who it is from.</summary>
    private const int WordMin = 4;

    /// <summary>What banks call payments, fees and interest: "Payment received" after a "Late payment fee" isn't from the same shop.</summary>
    private static readonly HashSet<string> OfPaymentsAndFees =
    [
        "PAYMENT", "PAYMENTS", "PAID", "AUTOPAY", "BPAY", "TRANSFER", "RECEIVED", "THANK", "THANKS", "CARD", "CREDIT",
        "FEES", "LATE", "ANNUAL", "INTEREST", "CHARGE", "CHARGES", "CHARGED",
    ];

    /// <summary>
    /// Those of these transactions that may be refunds: they say so, or share a word with something bought earlier from the same account, other than what payments and fees are called. What a
    /// person has linked or marked before with the same words on that account isn't one.
    /// </summary>
    /// <param name="said">Words on an account that a person says now aren't one.</param>
    /// <param name="isBought">Whether money that left with these words was a purchase; null when any was.</param>
    public static async Task<HashSet<Guid>> MayBeRefundsAsync(
        ProsperaDbContext db, IEnumerable<TransactionEntity> rows, TransferWords words, CancellationToken ct, (Guid AccountId, string Words)? said = null, Func<string, bool>? isBought = null)
    {
        var arrived = rows.Where(r => r.AmountCents > 0).DistinctBy(r => r.Id).ToList();
        if (arrived.Count == 0) return [];
        var accounts = arrived.Select(r => r.AccountId).Distinct().ToArray();
        var known = (await db.Transactions.AsNoTracking().WithoutStraightThrough(db)
                .Where(t => accounts.Contains(t.AccountId) && t.AmountCents > 0 && (t.TransferId != null || t.TransferAccountId != null) && (t.LinkedBy == LinkSource.None || t.LinkedBy == LinkSource.Person))
                .Select(t => new { t.AccountId, t.MatchText }).Distinct().ToListAsync(ct))
            .Select(t => (t.AccountId, words.Of(t.AccountId, true, t.MatchText))).ToHashSet();
        if (said is { } about) known.Add(about);
        var bought = (await db.Transactions.AsNoTracking()
                .Where(t => accounts.Contains(t.AccountId) && t.AmountCents < 0 && t.TransferId == null && t.TransferAccountId == null)
                .GroupBy(t => new { t.AccountId, t.MatchText }).Select(g => new { g.Key.AccountId, g.Key.MatchText, First = g.Min(t => t.Date) }).ToListAsync(ct))
            .Where(t => isBought?.Invoke(t.MatchText) != false).SelectMany(t => Long(t.MatchText).Select(word => (Key: (t.AccountId, word), t.First)))
            .GroupBy(w => w.Key).ToDictionary(g => g.Key, g => g.Min(w => w.First));
        return
        [
            .. arrived.Where(r => !known.Contains((r.AccountId, words.Of(r.AccountId, true, r.MatchText)))
                    && (SaysSo().IsMatch(r.MatchText) || Long(r.MatchText).Any(word => bought.TryGetValue((r.AccountId, word), out var first) && first <= r.Date)))
                .Select(r => r.Id),
        ];
    }

    private static IEnumerable<string> Long(string matchText) => Letters().Matches(matchText).Select(m => m.Value).Where(word => word.Length >= WordMin && !OfPaymentsAndFees.Contains(word)).Distinct();

    [GeneratedRegex(@"\b(REFUND|REFUNDED|REVERSAL|REVERSED|CHARGEBACK|RETURN|RETURNED)\b")]
    private static partial Regex SaysSo();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Letters();
}
