using Microsoft.EntityFrameworkCore;

namespace Potager.Data;

/// <summary>The garden only notes who did a job, picked, filled, moved or added something. That isn't a record about them, so it never stops anyone being removed.</summary>
public sealed class GardenPeople(PotagerDbContext db) : IAboutPeople
{
    public string Module => PotagerModule.Id;

    /// <summary>Every column that points at a person, by the model, so that none is forgotten.</summary>
    public static IReadOnlyList<(string Table, string Column)> Pointing(DbContext db) =>
        [.. db.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()).Where(k => k.PrincipalEntityType.ClrType == typeof(PersonRow)).Select(k => (k.DeclaringEntityType.GetTableName()!, k.Properties[0].GetColumnName())).Order()];

    public Task<bool> HoldsAsync(Guid person, CancellationToken ct) => Task.FromResult(false);

    // Table and column are the model's own; the people are parameters.
#pragma warning disable EF1002, EF1003
    public async Task<bool> PointsAtAsync(Guid person, CancellationToken ct)
    {
        foreach (var (table, column) in Pointing(db))
        {
            if (await db.Database.SqlQueryRaw<bool>($"SELECT EXISTS (SELECT 1 FROM {PotagerDbContext.Schema}.{table} WHERE {column} = {{0}}) AS \"Value\"", person).SingleAsync(ct)) return true;
        }

        return false;
    }

    public async Task MoveAsync(Guid from, Guid to, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (table, column) in Pointing(db)) await db.Database.ExecuteSqlRawAsync($"UPDATE {PotagerDbContext.Schema}.{table} SET {column} = {{1}} WHERE {column} = {{0}}", [from, to], ct);
        await transaction.CommitAsync(ct);
    }
#pragma warning restore EF1002, EF1003
}
