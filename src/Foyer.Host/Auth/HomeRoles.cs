using System.Collections.Concurrent;
using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Auth;

/// <summary>
/// With Foyer's own accounts no token says adult or child: the membership alone does (ADR-0029, section 2). Read here until ADR-0028's step 2c has it read for every provider. What was read holds for a second,
/// as what somebody may open does (<see cref="Parts.PartsStore"/>).
/// </summary>
internal sealed class HomeRoles(IServiceScopeFactory scopes, IOptions<FoyerAuthOptions> auth, IZones zones, TimeProvider clock)
{
    private static readonly TimeSpan Holds = TimeSpan.FromSeconds(1);
    private readonly ConcurrentDictionary<string, (string? Role, long At)> known = new(StringComparer.Ordinal);

    /// <summary>Null for a guest, or somebody with no place here. A database that doesn't answer is thrown: taken for "no place here", it would end what they have.</summary>
    public async Task<string?> OfAsync(string subject)
    {
        if (known.TryGetValue(subject, out var kept) && clock.GetElapsedTime(kept.At) < Holds) return kept.Role;
        var (at, today, issuer) = (clock.GetTimestamp(), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime), auth.Value.Authority);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var kind = await (from s in db.SignIns.AsNoTracking()
                          join p in db.People on s.PersonId equals p.Id
                          join m in db.Memberships on p.Id equals m.PersonId
                          where s.Subject == subject && p.Subject == subject && (s.Issuer == null || s.Issuer == issuer) && (m.EndsOn == null || m.EndsOn >= today)
                          select (short?)m.Kind).FirstOrDefaultAsync();
        var role = kind switch { MembershipEntity.Adult => Roles.Adult, MembershipEntity.Child => Roles.Child, _ => null };
        if (known.Count > 1000) known.Clear();
        known[subject] = (role, at);
        return role;
    }
}
