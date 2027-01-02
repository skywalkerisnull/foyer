using Microsoft.EntityFrameworkCore;

namespace Tablinum.Data;

/// <summary>
/// Whose job or turn with the bins it is, and who did it, aren't records about somebody (ADR-0014): when they go, their jobs are anyone's, their turn is over and what they did keeps their name.
/// </summary>
public sealed class HousePeople(TablinumDbContext db) : IAboutPeople
{
    public string Module => TablinumModule.Id;

    /// <summary>Said here, as the foreign keys are only in the migrations. Foyer's tests find one that's missing.</summary>
    public static IReadOnlyList<PersonColumn> Naming(DbContext db) =>
    [
        db.PersonColumn<BinTurnEntity>(nameof(BinTurnEntity.PersonId)), db.PersonColumn<BinsOutEntity>(nameof(BinsOutEntity.OutBy)), db.PersonColumn<BinsOutEntity>(nameof(BinsOutEntity.InBy)),
        db.PersonColumn<JobEntity>(nameof(JobEntity.PersonId)), db.PersonColumn<WorkEntity>(nameof(WorkEntity.PersonId)), db.PersonColumn<WorkEntity>(nameof(WorkEntity.RecordedBy)),
    ];

    public Task<bool> HoldsAsync(Guid person, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> PointsAtAsync(Guid person, CancellationToken ct) => db.AnyNamesAsync(Naming(db), person, ct);

    public async Task MoveAsync(Guid from, Guid to, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.GiveRowsAsync(Naming(db), from, to, ct);
        await transaction.CommitAsync(ct);
    }
}
