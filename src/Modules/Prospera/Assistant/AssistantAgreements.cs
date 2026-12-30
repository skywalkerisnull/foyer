using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prospera.Server.Auth;
using Prospera.Server.Data;

namespace Prospera.Server.Assistant;

/// <summary>A person, and when their agreement ends or ended; null when they have none.</summary>
/// <param name="SignsIn">Whether a sign-in is linked to them. Without one they can't agree.</param>
internal sealed record Agreement(Guid PersonId, string Name, DateTimeOffset? EndsAt, bool SignsIn)
{
    public bool Holds(DateTimeOffset now) => SignsIn && EndsAt > now;
}

internal static class AssistantAgreements
{
    /// <summary>
    /// Since when the page has said that assistants may change categories and rules. Before, it said that they only read, so what was agreed to then counts for
    /// nothing now. Move it whenever the page comes to say that assistants may do more.
    /// </summary>
    public static readonly DateTimeOffset SaidSince = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Everyone there is a person for, in the order they were added: an assistant sees the figures of all of them, whether they sign in or not.</summary>
    public static async Task<IReadOnlyList<Agreement>> AgreementsAsync(this ProsperaDbContext db, CancellationToken ct) =>
        await db.People.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new Agreement(p.Id, p.DisplayName, db.AssistantAgreements.Where(a => a.PersonId == p.Id && a.AgreedAt >= SaidSince).Select(a => (DateTimeOffset?)a.EndsAt).SingleOrDefault(), p.Subject != null))
            .ToListAsync(ct);

    /// <summary>
    /// Holds every person's row until the transaction ends. Agreeing and unlinking both take it, so an agreement is either there to be
    /// ended by an unlink or is given after it, by someone who still signs in.
    /// </summary>
    public static Task LockPeopleAsync(this ProsperaDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM people ORDER BY id FOR UPDATE", ct);

    /// <summary>Whether assistants are let in: everyone agrees now. Joint figures can't be divided, so one missing stops it for all, and so does
    /// one with no sign-in: unlinking someone must not take away their say.</summary>
    public static bool Allow(this IReadOnlyList<Agreement> agreements, DateTimeOffset now) => agreements.Count > 0 && agreements.All(a => a.Holds(now));

    /// <summary>Whether assistants may read, and change what is marked, in the household this request is for. Read again each time, so it counts from the next call. Never while people have nowhere to agree or stop (<see cref="AssistantOptions"/>).</summary>
    public static async Task<bool> AssistantsMayReadAsync(this HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<AssistantOptions>>().Value.Offered
        && (await context.RequestServices.GetRequiredService<ProsperaDbContext>().AgreementsAsync(context.RequestAborted)).Allow(context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
}
