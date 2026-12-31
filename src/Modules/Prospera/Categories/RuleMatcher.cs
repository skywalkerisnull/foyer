using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Categories;

/// <summary>A rule as it is matched: its text in <see cref="Transactions.MatchText"/> form, and its account when it has only one. One that says what it matches is money back is only for money in.</summary>
public sealed record Rule(string MatchText, Guid? AccountId, Guid CategoryId, Guid? ForBudgetId = null, MoneyBackKind MoneyBack = MoneyBackKind.None);

/// <summary>Chooses a category from a description.</summary>
public static class RuleMatcher
{
    /// <summary>The category of the first rule whose text the description contains; null when none does.</summary>
    public static Guid? Match(string matchText, Guid accountId, long cents, IReadOnlyList<Rule> ordered) => First(matchText, accountId, cents, ordered)?.CategoryId;

    /// <summary>That rule, for whose the purchase is as well, and whether it is money back.</summary>
    public static Rule? First(string matchText, Guid accountId, long cents, IReadOnlyList<Rule> ordered) =>
        ordered.FirstOrDefault(r => (r.AccountId is null || r.AccountId == accountId) && (r.MoneyBack == MoneyBackKind.None || cents > 0) && matchText.Contains(r.MatchText, StringComparison.Ordinal));

    /// <summary>The rules in the order they are tried, without those whose category is archived.</summary>
    internal static async Task<IReadOnlyList<Rule>> ActiveRulesAsync(this ProsperaDbContext db, CancellationToken ct) =>
        await db.CategoryRules.Where(r => !r.Category.Archived).OrderBy(r => r.Position).ThenBy(r => r.Id)
            .Select(r => new Rule(r.MatchText, r.AccountId, r.CategoryId, r.ForBudgetId, r.MoneyBack)).ToListAsync(ct);
}
