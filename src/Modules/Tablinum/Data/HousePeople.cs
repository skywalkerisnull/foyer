using Microsoft.EntityFrameworkCore;

namespace Tablinum.Data;

/// <summary>
/// Whose job it is and who did it aren't records about somebody (ADR-0014): when they go, their jobs are anyone's and what they did keeps their name.
/// </summary>
public sealed class HousePeople(TablinumDbContext db) : IAboutPeople
{
    public string Module => TablinumModule.Id;

    public Task<bool> HoldsAsync(Guid person, CancellationToken ct) => Task.FromResult(false);

    public async Task<bool> PointsAtAsync(Guid person, CancellationToken ct) =>
        await db.Jobs.AnyAsync(j => j.PersonId == person, ct) || await db.Work.AnyAsync(w => w.PersonId == person || w.RecordedBy == person, ct);

    public async Task MoveAsync(Guid from, Guid to, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Jobs.Where(j => j.PersonId == from).ExecuteUpdateAsync(j => j.SetProperty(x => x.PersonId, to), ct);
        await db.Work.Where(w => w.PersonId == from).ExecuteUpdateAsync(w => w.SetProperty(x => x.PersonId, to), ct);
        await db.Work.Where(w => w.RecordedBy == from).ExecuteUpdateAsync(w => w.SetProperty(x => x.RecordedBy, to), ct);
        await transaction.CommitAsync(ct);
    }
}
