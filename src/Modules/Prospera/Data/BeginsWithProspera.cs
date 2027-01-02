using Prospera.Server.Budgets;
using Prospera.Server.Categories;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Data;

/// <summary>
/// What a home has in Prospera before anybody does anything: the house's own budget, and the categories to begin with, unless it has any. The first home gets them as Foyer starts, by the same two.
/// </summary>
/// <remarks>What forecasts assume has no row until somebody changes it, in the first home too. The counts that a home's version is the sum of come with its first write, by the trigger.</remarks>
internal sealed class BeginsWithProspera(ProsperaDbContext db, HouseholdClock clock) : IBeginsAHome
{
    public string Part => ProsperaModule.Id;

    public async Task BeginAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.AddStarterCategoriesAsync(ct);
        await db.AddMissingBudgetsAsync(clock.Today(), ct);
        await transaction.CommitAsync(ct);
    }
}
