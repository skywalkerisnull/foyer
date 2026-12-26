using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Assistant;

/// <summary>Someone who signs in, and when their agreement ends or ended; null when they have none.</summary>
internal sealed record Agreement(Guid PersonId, string Name, DateTimeOffset? EndsAt)
{
    public bool Holds(DateTimeOffset now) => EndsAt > now;
}

internal static class AssistantAgreements
{
    /// <summary>Everyone who signs in, in the order they were added.</summary>
    public static async Task<IReadOnlyList<Agreement>> AgreementsAsync(this ProsperaDbContext db, CancellationToken ct) =>
        await db.People.Where(p => p.Subject != null).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new Agreement(p.Id, p.DisplayName, db.AssistantAgreements.Where(a => a.PersonId == p.Id).Select(a => (DateTimeOffset?)a.EndsAt).SingleOrDefault()))
            .ToListAsync(ct);

    /// <summary>
    /// Holds every person's row until the transaction ends. Agreeing and unlinking both take it, so an agreement is either there to be
    /// ended by an unlink or is given after it, by someone who still signs in.
    /// </summary>
    public static Task LockPeopleAsync(this ProsperaDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM people ORDER BY id FOR UPDATE", ct);

    /// <summary>Whether assistants may read: everyone who signs in agrees now. Joint figures can't be divided, so one missing stops it for all.</summary>
    public static bool Allow(this IReadOnlyList<Agreement> agreements, DateTimeOffset now) => agreements.Count > 0 && agreements.All(a => a.Holds(now));
}
