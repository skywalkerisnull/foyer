using Prospera.Server.Transactions;
using Prospera.Server.Web;

namespace Prospera.Server.Search;

/// <summary>One word of a search. <see cref="Cents"/> is its size when it reads as an amount.</summary>
internal sealed record SearchTerm(string Text, long? Cents);

/// <summary>
/// What was typed into a search, and how well a thing matches it. Every word must match, in any order, ignoring case. The
/// ranks are: 0 exactly its name, 1 the start of its name or every word naming its kind, 2 the starts of words in its name,
/// 3 anywhere else.
/// </summary>
internal sealed record SearchTerms(string Whole, IReadOnlyList<SearchTerm> Terms)
{
    public const int TextMax = 100;
    public const int Exact = 0, Start = 1, WordStart = 2, Anywhere = 3;

    public bool IsEmpty => Terms.Count == 0;

    public static SearchTerms Parse(string text)
    {
        var whole = MatchText.From(text);
        var terms = whole.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t != "$")
            .Select(t => new SearchTerm(t, MoneyText.TryParse(t, out var cents) ? Math.Abs(cents) : null))
            .ToList();
        return new(whole, terms);
    }

    /// <summary>How well a thing matches, or null when a word matches nothing about it.</summary>
    /// <param name="name">What it is called.</param>
    /// <param name="others">What else is said about it.</param>
    /// <param name="kind">Words that mean its kind, such as "mortgage home loan".</param>
    /// <param name="cents">Its amount, for what can be found by amount.</param>
    public int? Rank(string name, IEnumerable<string> others, string kind = "", long? cents = null)
    {
        if (IsEmpty) return null;
        var upper = MatchText.From(name);
        var rest = others.Select(MatchText.From).ToList();
        var words = kind.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var term in Terms)
        {
            if (!upper.Contains(term.Text, StringComparison.Ordinal)
                && !rest.Any(o => o.Contains(term.Text, StringComparison.Ordinal))
                && !words.Any(w => Means(term.Text, w))
                && !(term.Cents is { } size && cents is { } amount && Math.Abs(amount) == size))
            {
                return null;
            }
        }

        if (upper == Whole) return Exact;
        if (upper.StartsWith(Whole, StringComparison.Ordinal)) return Start;
        // Naming a kind is as good as starting a name: "loan" leads with the loans, not with whatever begins with the word.
        if (Terms.All(t => words.Any(w => Means(t.Text, w)))) return Start;
        return Terms.All(t => StartsAWord(upper, t.Text)) ? WordStart : Anywhere;
    }

    // A kind's word is meant when it is typed whole, or far enough in: "car" isn't yet "card".
    private static bool Means(string term, string word) =>
        word == term || (term.Length >= 4 && word.StartsWith(term, StringComparison.Ordinal));

    private static bool StartsAWord(string name, string term)
    {
        for (var at = name.IndexOf(term, StringComparison.Ordinal); at >= 0; at = name.IndexOf(term, at + 1, StringComparison.Ordinal))
        {
            if (at == 0 || !char.IsLetterOrDigit(name[at - 1])) return true;
        }

        return false;
    }
}
