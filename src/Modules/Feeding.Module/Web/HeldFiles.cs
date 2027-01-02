using System.Security.Claims;
using Feeding.Data;
using Feeding.Models.Persistence;
using Foyer;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Web;

/// <summary>
/// What waits between two pages, for whoever sent it and in the home it was sent in: a file that's been looked at, so that it needn't be chosen again to be brought in, and then what wasn't brought in, to be said on the
/// page that follows. In the database, as the next page may come from another container. One of each for each person: the next takes its place.
/// </summary>
internal sealed class HeldFiles(IDbContextFactory<FeedingContext> contexts, TimeProvider clock)
{
    /// <summary>The file, and what was said of it.</summary>
    public const string File = "file", Told = "told";

    /// <returns>What to ask for it by.</returns>
    public async Task<string> HoldAsync(ClaimsPrincipal person, string what, byte[] content, TimeSpan howLong)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await ForgetAsync(db);
        var held = new HeldFile { Person = Key(person), What = what, Id = Guid.NewGuid(), Content = content, Until = clock.GetUtcNow().UtcDateTime + howLong };
        await db.UpsertAsync(held, CancellationToken.None);
        return held.Id.ToString("N");
    }

    /// <summary>None when it isn't held any more, or another has taken its place.</summary>
    public async Task<byte[]?> FindAsync(ClaimsPrincipal person, string what, string? id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ForgetAsync(db);
        if (!Guid.TryParse(id, out var one)) return null;
        var key = Key(person);
        return await db.HeldFiles.AsNoTracking().Where(h => h.Person == key && h.What == what && h.Id == one).Select(h => h.Content).FirstOrDefaultAsync(ct);
    }

    public async Task DropAsync(ClaimsPrincipal person, string what, string? id)
    {
        if (!Guid.TryParse(id, out var one)) return;
        await using var db = await contexts.CreateDbContextAsync();
        var key = Key(person);
        await db.HeldFiles.Where(h => h.Person == key && h.What == what && h.Id == one).ExecuteDeleteAsync();
    }

    /// <summary>Anyone's in this home whose time is over.</summary>
    private async Task ForgetAsync(FeedingContext db)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.HeldFiles.Where(h => h.Until <= now).ExecuteDeleteAsync();
    }

    private static string Key(ClaimsPrincipal person) => SignInKey.Of(person) ?? throw new ApiUnauthorizedException();
}
