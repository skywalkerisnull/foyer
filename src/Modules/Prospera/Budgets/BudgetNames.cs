using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Budgets;

/// <summary>What the budgets are called where a purchase is said to be for one.</summary>
internal static class BudgetNames
{
    public const string Household = "Household";

    public static Task<Dictionary<Guid, string>> BudgetNamesAsync(this ProsperaDbContext db, CancellationToken ct) =>
        db.Budgets.AsNoTracking().Select(b => new { b.Id, Name = b.Person == null ? Household : b.Person.DisplayName }).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
}
