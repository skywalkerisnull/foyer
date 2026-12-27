using Prospera.Server.Data;

namespace Prospera.Server.Search;

/// <summary>Which transactions a search finds. /v1/search and the transactions list share it, so "See all" shows the same ones.</summary>
internal static class TransactionSearch
{
    /// <summary>Those with every word in the description or note, or, for an amount, of that size in or out.</summary>
    public static IQueryable<TransactionEntity> Matching(this IQueryable<TransactionEntity> query, SearchTerms search)
    {
        foreach (var term in search.Terms)
        {
            // EF sends the word as a parameter, with % and _ taken as themselves.
            var text = term.Text;
            if (term.Cents is { } size)
            {
                query = query.Where(t => t.AmountCents == size || t.AmountCents == -size || t.MatchText.Contains(text) || t.Note.ToUpper().Contains(text));
            }
            else
            {
                query = query.Where(t => t.MatchText.Contains(text) || t.Note.ToUpper().Contains(text));
            }
        }

        return query;
    }
}
