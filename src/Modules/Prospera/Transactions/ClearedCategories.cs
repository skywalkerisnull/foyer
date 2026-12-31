using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Categories;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>
/// A transfer has no category, so a person's link takes one off. The change record keeps which it was, and undoing the
/// link puts it back from there.
/// </summary>
internal static class ClearedCategories
{
    private const string Cleared = "category_cleared", Restored = "category_restored", IdField = "category_id", SourceField = "category_by";

    /// <summary>Takes the categories off transactions that become transfers, and records them.</summary>
    public static async Task ClearAsync(ProsperaDbContext db, ChangeRecorder changes, IEnumerable<TransactionEntity> rows, CancellationToken ct)
    {
        var sorted = rows.Where(r => r.CategoryId is not null).ToList();
        if (sorted.Count == 0) return;
        var names = await NamesAsync(db, sorted.Select(r => r.CategoryId!.Value), ct);
        foreach (var row in sorted)
        {
            var id = row.CategoryId!.Value;
            changes.Record(RecordTypes.Transaction, row.Id, Cleared, [new("category", names[id], null), new(IdField, id.ToString(), null), new(SourceField, row.CategorisedBy.ToString(), null),
                .. row.MoneyBack.Recorded() is { } back ? [new FieldChange(MoneyBackKinds.Field, back, null)] : Array.Empty<FieldChange>()]);
            (row.CategoryId, row.CategorisedBy, row.MoneyBack) = (null, CategorySource.None, MoneyBackKind.None);
        }
    }

    /// <summary>
    /// Gives transactions that are no longer transfers back what was taken off them, unless the category has been deleted since. Each is given
    /// back once, so a category that was taken off by a person in between stays off.
    /// </summary>
    public static async Task RestoreAsync(ProsperaDbContext db, ChangeRecorder changes, IReadOnlyCollection<TransactionEntity> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r is { CategoryId: null, IsSplit: false }).Select(r => r.Id).ToArray();
        if (ids.Length == 0) return;
        var last = (await db.Changes.AsNoTracking().Include(c => c.Fields).Where(c => ids.Contains(c.RecordId) && (c.Action == Cleared || c.Action == Restored)).ToListAsync(ct))
            .GroupBy(c => c.RecordId).Select(g => g.MaxBy(c => c.Id)!).Where(c => c.Action == Cleared).ToDictionary(c => c.RecordId);
        if (last.Count == 0) return;
        var taken = last.ToDictionary(c => c.Key, c => Guid.Parse(c.Value.Fields.Single(f => f.Field == IdField).Old!));
        var names = await NamesAsync(db, taken.Values, ct);
        foreach (var row in rows.Where(r => taken.TryGetValue(r.Id, out var id) && names.ContainsKey(id)))
        {
            var id = taken[row.Id];
            (row.CategoryId, row.CategorisedBy) = (id, Enum.Parse<CategorySource>(last[row.Id].Fields.Single(f => f.Field == SourceField).Old!));
            // Records from before there was money back don't have it.
            row.MoneyBack = row.AmountCents > 0 && Enum.TryParse<MoneyBackKind>(last[row.Id].Fields.FirstOrDefault(f => f.Field == MoneyBackKinds.Field)?.Old, out var back) ? back : MoneyBackKind.None;
            changes.Record(RecordTypes.Transaction, row.Id, Restored, [new("category", null, names[id]),
                .. row.MoneyBack.Recorded() is { } given ? [new FieldChange(MoneyBackKinds.Field, null, given)] : Array.Empty<FieldChange>()]);
        }
    }

    private static Task<Dictionary<Guid, string>> NamesAsync(ProsperaDbContext db, IEnumerable<Guid> categories, CancellationToken ct)
    {
        var ids = categories.Distinct().ToArray();
        return db.Categories.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Group + ": " + c.Name, ct);
    }
}
