using Prospera.Forecasting.Checks;
using Prospera.Server.Loans;

namespace Prospera.Server.Savings;

/// <summary>Tells the interest a bank paid into an account from everything else in it.</summary>
internal static class InterestReceived
{
    private const string Interest = "INTEREST";
    /// <summary>Money in with one of these isn't what this account earned: somebody moved it here, it is another account's, or it is a loan's.</summary>
    private static readonly string[] Others = ["TRANSFER", "FROM", "DIRECT", "LOAN", "MORTGAGE", "CHARGED", "FREE", "FEE", "FEES", "DEPOSIT", "TD", "DIVIDEND", "DISTRIBUTION", "BOND", "PURCHASE"];
    /// <summary>It is about interest that was paid, and changes what was.</summary>
    private static readonly string[] Corrects = ["REVERS", "REFUND", "ADJUST", "CORRECTION", "REBATE", "BACKDATED", "BACKPAY", "NET OF", "LESS TAX", "AFTER TAX"];

    /// <summary>
    /// Interest is money in that the bank calls interest in a word of its own, or that has a category for it, and says nothing that makes it another
    /// thing. A row that corrects interest or takes tax from it, or a bonus that isn't said to be interest, puts its day in doubt.
    /// </summary>
    /// <param name="lines">None of them transfers.</param>
    public static (IReadOnlyList<Entry> Paid, IReadOnlyList<DateOnly> Doubtful) Find(IEnumerable<LoanLine> lines)
    {
        var (paid, doubtful) = (new List<Entry>(), new List<DateOnly>());
        foreach (var transaction in lines.GroupBy(l => l.TransactionId))
        {
            var (first, cents) = (transaction.First(), transaction.Sum(l => l.AmountCents));
            if (cents == 0) continue;
            var words = Words(first.MatchText);
            var says = words.Contains(Interest);
            var isOthers = words.Any(Others.Contains);
            if (IsTax(first.MatchText, words) || (says && Corrects.Any(c => first.MatchText.Contains(c, StringComparison.Ordinal)))) doubtful.Add(first.Date);
            else if (cents > 0 && !isOthers && (says || transaction.All(InterestTransactions.IsSortedAsInterest))) paid.Add(new(first.Date, cents));
            else if (cents > 0 && !isOthers && !says && words.Contains("BONUS")) doubtful.Add(first.Date);
        }

        return (paid, doubtful);
    }

    /// <summary>Tax that the bank keeps from interest, not what somebody pays the tax office.</summary>
    private static bool IsTax(string text, HashSet<string> words) =>
        text.Contains("WITHHOLD", StringComparison.Ordinal) || words.Contains("TFN") || words.Contains("WHT") || (words.Contains("TAX") && words.Contains(Interest));

    private static HashSet<string> Words(string text) => [.. new string([.. text.Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
}
