using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Tablinum.Data;

namespace Tablinum.Infrastructure;

/// <summary>Someone in <c>home.people</c>, which any part may read.</summary>
public sealed record HomePerson(Guid Id, string Name, string? Subject);

public sealed class Household(TablinumDbContext db)
{
    private IReadOnlyList<HomePerson>? people;

    /// <summary>Everyone, adults first.</summary>
    public async Task<IReadOnlyList<HomePerson>> PeopleAsync(CancellationToken ct) =>
        people ??= await db.Database.SqlQuery<HomePerson>($"SELECT id AS \"Id\", name AS \"Name\", subject AS \"Subject\" FROM home.people ORDER BY role, created_at, id").ToListAsync(ct);

    /// <summary>Whoever is asking; null for a sign-in Foyer has no person for yet.</summary>
    public async Task<HomePerson?> MeAsync(ClaimsPrincipal user, CancellationToken ct) =>
        (user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value is { Length: > 0 } subject ? (await PeopleAsync(ct)).FirstOrDefault(p => p.Subject == subject) : null;
}
