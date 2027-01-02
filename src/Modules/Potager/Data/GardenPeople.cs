using Microsoft.EntityFrameworkCore;

namespace Potager.Data;

/// <summary>The garden only notes who did a job, picked, filled, sprayed, moved or added something, whose job it is, and who has been told or is waiting to be. That isn't a record about them, so it never stops anyone being removed.</summary>
public sealed class GardenPeople(PotagerDbContext db) : IAboutPeople
{
    public string Module => PotagerModule.Id;

    public static IReadOnlyList<PersonColumn> Naming(DbContext db) => db.PersonColumns<PersonRow>();

    public Task<bool> HoldsAsync(Guid person, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> PointsAtAsync(Guid person, CancellationToken ct) => db.AnyNamesAsync(Naming(db), person, ct);

    public async Task MoveAsync(Guid from, Guid to, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.GiveRowsAsync(Naming(db), from, to, ct);
        await transaction.CommitAsync(ct);
    }
}
