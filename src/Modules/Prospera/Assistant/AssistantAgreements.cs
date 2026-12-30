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

    /// <summary>Everyone there is a person for, in the order they were added, whether they sign in or not.</summary>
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

    /// <summary>Whose records a person's assistant is answered from now; null when it isn't let in, because that person doesn't agree themselves. Whether anyone else does changes only what it sees.</summary>
    public static Sight? SightOf(this IReadOnlyList<Agreement> agreements, Guid? personId, DateTimeOffset now) =>
        agreements.Any(a => a.PersonId == personId && a.Holds(now)) ? new(personId!.Value, agreements.Where(a => a.Holds(now)).Select(a => a.PersonId)) : null;

    /// <summary>
    /// Lets an assistant's request in, by narrowing what it can read to what its person's agreement and the others' cover. False when that person doesn't agree now, or people have nowhere to agree or stop
    /// (<see cref="AssistantOptions"/>). Read again for each request, so what someone allows or stops counts from the next one.
    /// </summary>
    public static async Task<bool> NarrowForAssistantAsync(this HttpContext context)
    {
        var (services, ct) = (context.RequestServices, context.RequestAborted);
        var db = services.GetRequiredService<ProsperaDbContext>();
        if (db.IsNarrowed) return true;
        if (!services.GetRequiredService<IOptions<AssistantOptions>>().Value.Offered || SignIn.From(context.User) is not { } caller) return false;
        Sight? sight;
        // Apart from the request's own, which can only be narrowed before anything has used it.
        await using (var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope())
        {
            var all = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            var me = await all.People.Where(p => p.Issuer == caller.Issuer && p.Subject == caller.Subject).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
            sight = (await all.AgreementsAsync(ct)).SightOf(me, services.GetRequiredService<TimeProvider>().GetUtcNow());
        }

        if (sight is null) return false;
        db.Narrow(sight);
        await db.ReadSeenAsync(ct);
        context.Response.Headers[SeenHeader] = $"{sight}";
        return true;
    }

    /// <summary>On every answer to an assistant: whose records it is from. The tool hands it back when it has the call written down.</summary>
    public const string SeenHeader = "X-Prospera-Seen";
}
