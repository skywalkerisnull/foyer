using System.Collections.Concurrent;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Foyer.Host.Auth;

/// <summary>
/// With Foyer's own accounts no token says adult or child: the membership alone does (ADR-0029, section 2). Read here until ADR-0028's step 2c has it read for every provider. What was read holds for a second,
/// as what somebody may open does (<see cref="Parts.PartsStore"/>).
/// </summary>
internal sealed class HomeRoles(IServiceScopeFactory scopes, IOptions<FoyerAuthOptions> auth, IZones zones, ISettings settings, TimeProvider clock)
{
    private static readonly TimeSpan Holds = TimeSpan.FromSeconds(1);
    private readonly ConcurrentDictionary<string, (string? Role, long At)> known = new(StringComparer.Ordinal);

    /// <summary>Null for a guest, or somebody with no place here. While the database doesn't answer, what was read last does for as long as it does elsewhere (ADR-0007). After that it's thrown: taken for "no place here", it would end what they have.</summary>
    public async Task<string?> OfAsync(string subject)
    {
        var has = known.TryGetValue(subject, out var kept);
        if (has && clock.GetElapsedTime(kept.At) < Holds) return kept.Role;
        try
        {
            return await ReadAsync(subject);
        }
        catch (Exception why) when (why is NpgsqlException or InvalidOperationException { InnerException: NpgsqlException })
        {
            return has && clock.GetElapsedTime(kept.At) < settings.Get(ServerSettings.PartsMakeDo) ? kept.Role : throw new PartsUnknownException(why);
        }
    }

    private async Task<string?> ReadAsync(string subject)
    {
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
