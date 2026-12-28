using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// Who may change a part that opens only to those let in: an adult who's in. Someone the server's settings
/// name (<c>Home:FirstIn</c>) may always let themselves in, so there's a first, and a way back when the only one in has lost their sign-in. Only
/// people who have signed in are let in: anyone else is a name, and whoever signs in by it first would have their place.
/// </summary>
public sealed class LettingIn(HomeDbContext db, ModuleSet modules, PartsStore parts, IConfiguration configuration)
{
    /// <summary>The adults who are in.</summary>
    public async Task<IReadOnlyList<Guid>> AdultsInAsync(string part, CancellationToken ct) =>
        await (from a in db.PersonAccess.AsNoTracking() join p in db.People on a.PersonId equals p.Id
               where a.What == part && a.Allowed && p.Subject != null && p.SignedInAsAdult == true
               select p.Id).ToListAsync(ct);

    /// <summary>Whether they're named, by what they sign in with, as one who may let themselves in.</summary>
    public bool MayEnter(ClaimsPrincipal user)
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

    /// <summary>The parts whose affairs aren't this adult's: open only to those let in, and they aren't.</summary>
    public async Task<IReadOnlySet<string>> ClosedToAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var closed = (await parts.AllAsync(ct)).Values.Where(p => p.LetInOnly).ToList();
        if (closed.Count == 0) return new HashSet<string>();
        var subject = PeopleRules.Read(user)?.Subject;
        var me = await db.People.Where(p => p.Subject != null && p.Subject == subject).Select(p => p.Id).FirstOrDefaultAsync(ct);
        var theirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in closed) if (!MayChange(part, await AdultsInAsync(part.Id, ct), me)) theirs.Add(part.Id);
        return theirs;
    }

    /// <summary>
    /// The name of a part that something was said of someone for, by those in it, when the adult asking isn't. Removing them would undo it. Holds those parts
    /// until the transaction ends, so two people can't remove each other.
    /// </summary>
    public async Task<string?> RemovalStoppedByAsync(Guid person, string? asking, CancellationToken ct)
    {
        var closed = await db.Database.SqlQuery<string>($"SELECT id FROM home.parts WHERE let_in_only ORDER BY id FOR UPDATE").ToListAsync(ct);
        var stopped = await db.PersonAccess.Where(a => a.PersonId == person && closed.Contains(a.What)
            && !db.PersonAccess.Any(mine => mine.What == a.What && mine.Allowed && db.People.Any(p => p.Id == mine.PersonId && p.Subject == asking))).Select(a => a.What).FirstOrDefaultAsync(ct);
        return stopped is null ? null : modules.Known.FirstOrDefault(m => m.Id == stopped)?.Name ?? stopped;
    }
}
