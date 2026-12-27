using Prospera.Server.Transactions;

namespace Prospera.Server.Categories;

/// <summary>Suggests the text of a rule from a transaction's description.</summary>
public static class RuleText
{
    private const int WordsWanted = 2;
    private const int LongWord = 4;

    /// <summary>What banks put in front of who was paid.</summary>
    private static readonly HashSet<string> Boilerplate =
        ["VISA", "MASTERCARD", "EFTPOS", "DEBIT", "CREDIT", "CARD", "DIRECT", "PURCHASE", "PAYMENT", "PAYPAL", "BPAY", "OSKO", "POS", "TO", "FROM", "AT", "-", "*"];

    /// <summary>
    /// The start of who was paid: past the bank's own words, up to two words of some length, and before any number (a shop's
    /// number, a date, a receipt), which differs each time. It is always found in the description by a rule.
    /// </summary>
    public static string Suggest(string description)
    {
        var words = MatchText.From(description).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var start = Array.FindIndex(words, w => !Boilerplate.Contains(w) && !IsNumber(w));
        if (start < 0) return Shorten(string.Join(' ', words));

        var chosen = new List<string>();
        foreach (var word in words.Skip(start))
        {
            if (chosen.Count > 0 && word.Any(char.IsDigit)) break;
            chosen.Add(word);
            if (chosen.Count(w => w.Length >= LongWord) == WordsWanted) break;
        }

        return Shorten(string.Join(' ', chosen));
    }

    private static bool IsNumber(string word) => word.Any(char.IsDigit) && !word.Any(char.IsLetter);

    private static string Shorten(string text) => text.Length <= Data.CategoryRuleEntity.TextMax ? text : text[..Data.CategoryRuleEntity.TextMax].TrimEnd();
}
