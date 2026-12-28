using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>A transaction, or one part of a split one: what is summed by category.</summary>
public sealed record CategoryLine
{
    public Guid TransactionId { get; init; }
    /// <summary>0 for a whole transaction, otherwise the part's number.</summary>
    public int Part { get; init; }
    public Guid AccountId { get; init; }
    public DateOnly Date { get; init; }
    /// <summary>Positive for money in, negative for money out.</summary>
    public long AmountCents { get; init; }
    /// <summary>Null when it has none, as a transfer always has.</summary>
    public Guid? CategoryId { get; init; }
    /// <summary>The budget the part, or else the transaction, was itself said to be for.</summary>
    public Guid? ForBudgetId { get; init; }
    /// <summary>The budget a person said that it is for: the part, or else the transaction.</summary>
    public Guid? SaidForId { get; init; }
    /// <summary>The payment that settled the transaction, by its id on the card.</summary>
    public Guid? SettledBy { get; init; }
    /// <summary>The budget that payment was from.</summary>
    public Guid? SettledFor { get; init; }
}

/// <summary>The one place that knows a transaction's category can be in its parts instead.</summary>
public static class CategoryLines
{
    /// <summary>A line for each transaction that isn't split and for each part of one that is, transfers included.</summary>
    public static IQueryable<CategoryLine> Query(ProsperaDbContext db) => Query(db, db.Transactions);

    /// <summary>The same for some of the transactions, such as those that aren't transfers.</summary>
    public static IQueryable<CategoryLine> Query(ProsperaDbContext db, IQueryable<TransactionEntity> transactions) =>
        from t in transactions
        from s in db.TransactionSplits.Where(s => s.TransactionId == t.Id).DefaultIfEmpty()
        select new CategoryLine
        {
            TransactionId = t.Id,
            Part = (int?)s!.Part ?? 0,
            AccountId = t.AccountId,
            Date = t.Date,
            AmountCents = (long?)s!.AmountCents ?? t.AmountCents,
            CategoryId = (Guid?)s!.CategoryId ?? t.CategoryId,
            // As Sharing.OwnOf.
            ForBudgetId = s!.ForBudgetId ?? (t.ForChosenBy == ForSource.Person ? t.ForBudgetId : t.SettledFor ?? t.ForBudgetId),
            SaidForId = s!.ForBudgetId ?? (t.ForChosenBy == ForSource.Person ? t.ForBudgetId : null),
            SettledBy = t.SettledBy,
            SettledFor = t.SettledFor,
        };

    /// <summary>The transactions in a category, whole or in part.</summary>
    public static IQueryable<TransactionEntity> InCategory(this IQueryable<TransactionEntity> transactions, ProsperaDbContext db, Guid categoryId)
    {
        var split = db.TransactionSplits.Where(s => s.CategoryId == categoryId).Select(s => s.TransactionId);
        return transactions.Where(t => t.CategoryId == categoryId || split.Contains(t.Id));
    }
}
