using Microsoft.EntityFrameworkCore;
using Prospera.Server.Categories;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

public sealed partial class TransactionGrpcService
{
    /// <summary>
    /// The category each may belong in, by the word a bank feed has for it. Not for one that has a category, is a transfer or a note, or that a rule sorts: a rule may be newer than the payment and not
    /// have been run over it. Nor where the payment's ids say different things.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> SuggestedAsync(IReadOnlyList<TransactionEntity> rows, CancellationToken ct)
    {
        var open = rows.Where(r => r is { CategoryId: null, IsSplit: false, IsTransfer: false } && r.AmountCents != 0).ToDictionary(r => r.Id);
        if (open.Count == 0 || !home.Get(ProsperaSettings.SuggestCategories)) return new Dictionary<Guid, Guid>();

        var ids = open.Keys.ToList();
        var words = (await db.FeedIds.Where(i => ids.Contains(i.TransactionId) && i.BankCategory != null).Select(i => new { i.TransactionId, i.BankCategory }).ToListAsync(ct)).ToLookup(i => i.TransactionId, i => i.BankCategory);
        if (words.Count == 0) return new Dictionary<Guid, Guid>();

        var rules = await db.ActiveRulesAsync(ct);
        var known = await db.Categories.Where(c => !c.Archived).Select(c => new KnownCategory(c.Id, c.Name, c.Kind)).ToListAsync(ct);
        var found = new Dictionary<Guid, Guid>();
        foreach (var its in words)
        {
            var row = open[its.Key];
            if (RuleMatcher.First(row.MatchText, row.AccountId, row.AmountCents, rules) is not null) continue;
            if (its.Select(w => ProviderCategories.Suggest(w, row.AmountCents, known)).Distinct().ToList() is [{ } only]) found[row.Id] = only;
        }

        return found;
    }
}
