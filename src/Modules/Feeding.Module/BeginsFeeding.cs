using Feeding.Data;
using Feeding.Models;
using Foyer;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module;

/// <summary>Gives a home that begins later what the first was given by a migration: a child without details, as there's always one for a page to show. They're named by whoever opens Feeding first.</summary>
internal sealed class BeginsFeeding(IDbContextFactory<FeedingContext> contexts, TimeProvider clock) : IBeginsAHome
{
    public string Part => "feeding";

    public async Task BeginAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // One that's been deleted or put away was there as well, so this home has begun.
        if (await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(ct)) return;
        db.Babies.Add(new Baby { ClientId = Guid.NewGuid(), CreatedAt = clock.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);
    }
}
