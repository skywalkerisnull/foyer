using Microsoft.EntityFrameworkCore;
using Npgsql;
using Prospera.Server.Data;
using Prospera.Server.StartAgain;

namespace Prospera.Server.People;

/// <summary>
/// Who Prospera's people are in Foyer (ADR-0014). Only their sign-in says so, and only they choose whose money is theirs, so an adult can link nobody here. Accounts, budgets and agreements are records about them:
/// they can't be removed from Foyer until they've unlinked themselves, and two who both have money here can't be made one.
/// </summary>
public sealed class ProsperaPeople(ProsperaDbContext db) : IAboutPeople
{
    public string Module => ProsperaModule.Id;

    public static IReadOnlyList<PersonColumn> Naming(DbContext db) => db.PersonColumns<HomePersonRow>();

    /// <summary>Also while "start again" keeps a copy they're in, as it can be put back.</summary>
    public async Task<bool> HoldsAsync(Guid person, CancellationToken ct) => await db.People.AnyAsync(p => p.HomePersonId == person, ct) || await KeptCopies.HaveAsync(db, person, ct);

    public Task<bool> PointsAtAsync(Guid person, CancellationToken ct) => HoldsAsync(person, ct);

    public async Task<bool> MayMoveAsync(Guid from, Guid to, CancellationToken ct) => !await HoldsAsync(from, ct) || !await HoldsAsync(to, ct);

    /// <summary>Their row stays as it is, with all that's theirs, and is the other's from then on.</summary>
    public async Task MoveAsync(Guid from, Guid to, CancellationToken ct)
    {
        if (!await MayMoveAsync(from, to, ct)) throw new InvalidOperationException("Both have money in Prospera.");
        await db.People.Where(p => p.HomePersonId == from).ExecuteUpdateAsync(s => s.SetProperty(p => p.HomePersonId, to), ct);
        await KeptCopies.MoveAsync(db, from, to, ct);
    }

    /// <summary>
    /// As Foyer starts: whoever signs in here and is known to Foyer by the same subject, and nobody else. One it knows by another is found as they next open Prospera (<see cref="SayWhoAsync"/>).
    /// The version before unlinks someone without knowing of this, so a row without a sign-in is nobody's.
    /// </summary>
    public static async Task FillAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        await db.People.Where(p => p.Subject == null && p.HomePersonId != null).ExecuteUpdateAsync(s => s.SetProperty(p => p.HomePersonId, (Guid?)null), ct);
        var waiting = await db.People.AsNoTracking().Where(p => p.Subject != null && p.HomePersonId == null).Select(p => new { p.Id, p.Subject }).ToListAsync(ct);
        if (waiting.Count == 0) return;
        var whose = await scope.ServiceProvider.GetRequiredService<IPeople>().WhoseAsync([.. waiting.Select(p => p.Subject!)], ct);
        foreach (var person in waiting) if (whose.TryGetValue(person.Subject!, out var one)) await SayAsync(db, person.Id, one, ct);
    }

    /// <summary>Writes down who somebody is as they ask, the first time Foyer can say.</summary>
    internal static async Task SayWhoAsync(ProsperaDbContext db, IPeople people, System.Security.Claims.ClaimsPrincipal user, PersonEntity person, CancellationToken ct)
    {
        if (person is not { HomePersonId: null, Subject: not null } || await people.MeAsync(user, ct) is not { } me) return;
        await SayAsync(db, person.Id, me.Id, ct);
        // Its version is another now, which what they do next goes by.
        await db.Entry(person).ReloadAsync(ct);
    }

    /// <summary>Unless they're somebody by now, or someone else here is that person already: then it stays empty, and nothing else goes by it.</summary>
    private static async Task SayAsync(ProsperaDbContext db, Guid id, Guid homes, CancellationToken ct)
    {
        try
        {
            await db.People.Where(p => p.Id == id && p.Subject != null && p.HomePersonId == null && !db.People.Any(o => o.HomePersonId == homes)).ExecuteUpdateAsync(s => s.SetProperty(p => p.HomePersonId, homes), ct);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation)
        {
            // Another page of theirs did it at the same moment, or they were removed just now.
        }
    }
}
