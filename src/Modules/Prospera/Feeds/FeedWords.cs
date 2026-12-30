using Prospera.Server.Imports.Parsing;
using Prospera.Server.Loans;

namespace Prospera.Server.Feeds;

/// <summary>Which of the words that a provider has for a payment are kept.</summary>
internal static class FeedWords
{
    /// <summary>
    /// The usual ones, for a payment. A row of no money is a note from the bank, such as a loan's new rate: for that it's the words that <see cref="BankNotes"/> can read, wherever they are and in one part or
    /// two, and otherwise all of them.
    /// </summary>
    /// <param name="cents">The row's amount.</param>
    /// <param name="words">What the provider has, the usual first.</param>
    public static string? Of(long cents, IReadOnlyList<string?> words)
    {
        var all = words.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cents != 0 || all.Count < 2) return all.FirstOrDefault();
        return all.Concat(all.SelectMany(a => all.Where(b => b != a).Select(b => $"{a} {b}"))).FirstOrDefault(IsNote)
            ?? all.Aggregate((a, b) => ImportText.Description(a, b) ?? a);

        static bool IsNote(string text) => ImportText.Description(text) is { } kept && BankNotes.IsNote(kept);
    }
}
