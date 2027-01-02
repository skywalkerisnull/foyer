using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Categories;

/// <summary>The categories a new household starts with, which it can then edit.</summary>
internal static class StarterCategories
{
    public static readonly IReadOnlyList<(CategoryKind Kind, string Group, string[] Names)> All =
    [
        (CategoryKind.Income, "Income", ["Salary", "Interest", "Dividends", "Other income"]),
        (CategoryKind.Spending, "Home", ["Rent", "Rates", "Insurance", "Repairs"]),
        (CategoryKind.Spending, "Utilities", ["Electricity and gas", "Water", "Internet and phone"]),
        (CategoryKind.Spending, "Food", ["Groceries", "Eating out", "Alcohol"]),
        (CategoryKind.Spending, "Transport", ["Fuel", "Public transport", "Tolls", "Registration and servicing"]),
        (CategoryKind.Spending, "Health", ["Medical", "Health insurance", "Fitness"]),
        (CategoryKind.Spending, "Personal", ["Clothing", "Personal grooming", "Hobbies", "Gifts"]),
        (CategoryKind.Spending, "Children", ["Childcare and school", "Activities"]),
        (CategoryKind.Spending, "Other", ["Subscriptions", "Holidays", "Professional memberships and events", "Fees", "Loan interest", "Other spending"]),
    ];

    /// <summary>For whatever adds a category or renames one: another with its name may be on its way.</summary>
    public const string Turn = "prospera.categories";

    /// <summary>Adds them when there are no categories at all. Safe when two servers start at once.</summary>
    public static async Task AddStarterCategoriesAsync(this IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.AddStarterCategoriesAsync(CancellationToken.None);
        await transaction.CommitAsync();
    }

    /// <summary>The same, in a transaction that is open already.</summary>
    public static async Task AddStarterCategoriesAsync(this ProsperaDbContext db, CancellationToken ct)
    {
        await db.TakeTurnAsync(Turn, ct);
        if (await db.Categories.AnyAsync(ct)) return;
        db.Categories.AddRange(All.SelectMany(g => g.Names.Select(name =>
            new CategoryEntity { Id = Guid.CreateVersion7(), Name = name, Group = g.Group, Kind = g.Kind })));
        await db.SaveChangesAsync(ct);
    }
}
