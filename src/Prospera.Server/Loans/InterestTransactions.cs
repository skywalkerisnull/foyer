using Prospera.Forecasting.Checks;

namespace Prospera.Server.Loans;

/// <summary>A transaction on a loan, or a part of a split one, with its category's name.</summary>
internal sealed record LoanLine(Guid TransactionId, bool IsPart, DateOnly Date, long AmountCents, string MatchText, string? Category);

/// <summary>Tells the interest a bank charged on a loan, and what it corrected, from the loan's other transactions.</summary>
internal static class InterestTransactions
{
    private const string Interest = "INTEREST";
    private static readonly string[] Corrects = ["REVERS", "REFUND", "ADJUST", "CORRECTION", "REBATE"];

    /// <summary>
    /// A charge is money out that the bank calls interest, or that has a category for it; a fee never is. Only the parts of a
    /// split one with such a category count, if it has any. A correction says that it is one, so a payment of interest isn't.
    /// </summary>
    /// <param name="lines">None of them transfers.</param>
    public static (IReadOnlyList<Entry> Charges, IReadOnlyList<Entry> Corrections) Find(IEnumerable<LoanLine> lines)
    {
        var (charges, corrections) = (new List<Entry>(), new List<Entry>());
        foreach (var transaction in lines.GroupBy(l => l.TransactionId))
        {
            var first = transaction.First();
            var sorted = transaction.Where(l => l.Category?.Contains(Interest, StringComparison.OrdinalIgnoreCase) == true).ToList();
            var says = first.MatchText.Contains(Interest, StringComparison.Ordinal);
            if (sorted.Count == 0 && (!says || first.MatchText.Split(' ').Any(w => w is "FEE" or "FEES"))) continue;
            var one = new Entry(first.Date, (sorted.Count > 0 ? sorted : [.. transaction]).Sum(l => l.AmountCents));
            if (Corrects.Any(w => first.MatchText.Contains(w, StringComparison.Ordinal))) corrections.Add(one);
            else if (one.Cents < 0) charges.Add(one with { Cents = -one.Cents });
        }

        return (charges, corrections);
    }
}
