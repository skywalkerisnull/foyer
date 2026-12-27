using System.Security.Claims;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// Who may change a part that opens only to those let in: an adult who's in. While no adult is, only someone the server's
/// settings name (<c>Home:FirstIn</c>) may let themselves in: not whoever signs in first.
/// </summary>
public sealed class LettingIn(HomeDbContext db, PartsStore parts, ModuleSet modules, IConfiguration configuration)
{
    /// <summary>The adults who are in.</summary>
    public async Task<IReadOnlyList<Guid>> AdultsInAsync(string part, CancellationToken ct) =>
        await (from a in db.PersonAccess.AsNoTracking() join p in db.People on a.PersonId equals p.Id
               where a.What == part && a.Allowed && (p.SignedInAsAdult ?? p.Role == (short)HouseholdRole.Adult)
               select p.Id).ToListAsync(ct);

    /// <summary>Whether they're named, by what they sign in with, as one who may be the first in.</summary>
    public bool MayBeFirst(ClaimsPrincipal user)
    {
        var named = (configuration["Home:FirstIn"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return user.IsAdult() && !user.IsAssistant() && user.Claims.Any(c => c.Type is "preferred_username" or "sub" && named.Contains(c.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Notes that someone was let in or put out, for everyone who's in to see. Saved with the change itself.</summary>
    public Task NoteAsync(string part, string who, string by, bool allowed, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"INSERT INTO home.access_changes (part, who, by_whom, allowed, at) VALUES ({part}, {who}, {by}, {allowed}, {at})", ct);

    public async Task<IReadOnlyList<AccessChangeEntity>> ChangesAsync(string part, CancellationToken ct) =>
        await db.AccessChanges.AsNoTracking().Where(c => c.Part == part).OrderByDescending(c => c.Id).Take(20).ToListAsync(ct);

    /// <summary>Whether this adult may change who can open it, or what they may do there.</summary>
    public static bool MayChange(PartStatus part, IReadOnlyList<Guid> adultsIn, Guid me) => !part.LetInOnly || adultsIn.Contains(me);

    /// <summary>The name of a part that someone was let into and the adult asking wasn't. Removing them would put them out of it.</summary>
    public async Task<string?> RemovalStoppedByAsync(Guid person, string? asking, CancellationToken ct)
    {
        var closed = (await parts.AllAsync(ct)).Values.Where(p => p.LetInOnly).Select(p => p.Id).ToArray();
        var stopped = await db.PersonAccess.Where(a => a.PersonId == person && a.Allowed && closed.Contains(a.What)
            && !db.PersonAccess.Any(mine => mine.What == a.What && mine.Allowed && db.People.Any(p => p.Id == mine.PersonId && p.Subject == asking))).Select(a => a.What).FirstOrDefaultAsync(ct);
        return stopped is null ? null : modules.Known.FirstOrDefault(m => m.Id == stopped)?.Name ?? stopped;
    }
}
