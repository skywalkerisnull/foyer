using Feeding.Data;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services.Ui;

/// <summary>Who the children are.</summary>
public static class Children
{
    /// <summary>The setting that was the only child's profile. It's still under this name only when the migration couldn't read it.</summary>
    public const string Unread = "BabyProfile";

    /// <summary>The one this work is about.</summary>
    public static IQueryable<Baby> This(FeedingContext db)
    {
        var id = WhoseRecords.Baby;
        return db.Babies.Where(b => b.Id == id);
    }

    /// <summary>
    /// Every name a child here is or was called, and whose, put away and deleted ones too. The one place they're read for hiding them from a
    /// model: a nickname, if there's ever one, belongs here.
    /// </summary>
    public static async Task<IReadOnlyList<(int Baby, string Name)>> NamesAsync(FeedingContext db, CancellationToken ct) =>
        [.. (await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).OrderBy(b => b.Id).Select(b => new { b.Id, b.Name }).ToListAsync(ct)).Where(b => b.Name.Trim().Length > 0).Select(b => (b.Id, b.Name))];

    public static Task<List<int>> IdsAsync(FeedingContext db, CancellationToken ct) => db.Babies.OrderBy(b => b.SortOrder).ThenBy(b => b.Id).Select(b => b.Id).ToListAsync(ct);
}
