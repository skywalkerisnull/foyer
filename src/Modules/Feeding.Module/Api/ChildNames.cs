using Feeding.Data;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>Every child there is, and what each is called where it has to be said.</summary>
internal static class ChildNames
{
    public static async Task<IReadOnlyList<(int Id, string Name)>> ReadAsync(FeedingContext db, CancellationToken ct) =>
        [.. (await db.Babies.AsNoTracking().OrderBy(b => b.SortOrder).ThenBy(b => b.Id).Select(b => new { b.Id, b.Name }).ToListAsync(ct)).Select((b, n) => (b.Id, b.Name is { Length: > 0 } name ? name : $"Child {n + 1}"))];

    /// <summary>The one this work is about, when there are several to tell apart.</summary>
    public static string? OneOfSeveral(IReadOnlyList<(int Id, string Name)> all) => all.Count > 1 ? all.Single(b => b.Id == WhoseRecords.Baby).Name : null;
}
