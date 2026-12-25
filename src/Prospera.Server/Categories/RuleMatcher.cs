using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Categories;

/// <summary>A rule as it is matched: its text in <see cref="Transactions.MatchText"/> form, and its account when it has only one.</summary>
public sealed record Rule(string MatchText, Guid? AccountId, Guid CategoryId);

/// <summary>Chooses a category from a description.</summary>
public static class RuleMatcher
{
    /// <summary>The category of the first rule whose text the description contains; null when none does.</summary>
    public static Guid? Match(string matchText, Guid accountId, IReadOnlyList<Rule> ordered) =>
        ordered.FirstOrDefault(r => (r.AccountId is null || r.AccountId == accountId) && matchText.Contains(r.MatchText, StringComparison.Ordinal))?.CategoryId;

    /// <summary>The rules in the order they are tried, without those whose category is archived.</summary>
    internal static async Task<IReadOnlyList<Rule>> ActiveRulesAsync(this ProsperaDbContext db, CancellationToken ct) =>
        await db.CategoryRules.Where(r => !r.Category.Archived).OrderBy(r => r.Position).ThenBy(r => r.Id)
            .Select(r => new Rule(r.MatchText, r.AccountId, r.CategoryId)).ToListAsync(ct);
}
