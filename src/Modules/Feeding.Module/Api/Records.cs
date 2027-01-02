using System.Linq.Expressions;
using Feeding.Data;
using Feeding.Models;
using Feeding.Services;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Timestamp = Google.Protobuf.WellKnownTypes.Timestamp;

namespace Feeding.Module.Api;

/// <summary>Reading, making once, and changing with care, the same for every kind of record.</summary>
internal sealed class Records(IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, TimeProvider clock)
{
    public DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<T> GetAsync<T>(int id, string what, Func<T, bool> isOne, CancellationToken ct, bool evenDeleted = false) where T : class, IRecord
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Set<T>().AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(e => e.Id == id, ct);
        return row is not null && isOne(row) && (evenDeleted || !row.IsDeleted) ? row : throw Problems.NotFound(what);
    }

    public async Task<List<T>> ListAsync<T>(Expression<Func<T, bool>> which, Expression<Func<T, DateTime>> newestBy, bool withDeleted, CancellationToken ct, int most = int.MaxValue) where T : class, IRecord
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = db.Set<T>().AsNoTracking();
        if (withDeleted) rows = rows.IgnoreQueryFilters([FeedingContext.Deleted]);
        return await rows.Where(which).OrderByDescending(newestBy).ThenByDescending(e => e.Id).Take(most).ToListAsync(ct);
    }

    /// <summary>
    /// What <paramref name="make"/> makes, or what it made last time this client id was sent. The id is a unique column, so this holds
    /// across restarts and when both arrive at once.
    /// </summary>
    public async Task<T> MakeOnceAsync<T>(Guid? clientId, string what, Func<T, bool> isOne, Func<Task<T>> make, CancellationToken ct) where T : class, IMadeOnce
    {
        if (await BeforeAsync() is { } before)
        {
            // It may be sent again because the container that saved it died before it told anyone.
            await changes.NotifyDataChanged();
            return before;
        }

        try
        {
            var made = await make();
            // Read back: the database keeps times to the microsecond.
            return await GetAsync(made.Id, what, isOne, ct, evenDeleted: true);
        }
        catch (DbUpdateException e) when (clientId is not null && e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return await BeforeAsync() ?? throw new InvalidOperationException("A client id was taken and then wasn't.", e);
        }

        async Task<T?> BeforeAsync()
        {
            if (clientId is null) return null;
            // Looked for among every child's: one made for another child is refused, not made again for this one.
            var whose = WhoseRecords.BabyOrNull;
            using var all = WhoseRecords.Everyone();
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.Set<T>().AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(e => e.ClientId == clientId, ct);
            if (row is null || isOne(row) && (row is not IOfABaby of || of.BabyId == whose)) return row;
            var problems = new Problems();
            problems.Add("client_id", "That id was used for something else.");
            problems.ThrowIfAny();
            return null;
        }
    }

    /// <summary>Changes a record if it's still as <paramref name="seen"/>. The row is held meanwhile, so of two at once the second is told.</summary>
    public async Task<T> UpdateAsync<T>(int id, Timestamp? seen, string what, Func<T, bool> isOne, Action<T> change, CancellationToken ct) where T : class, IRecord =>
        await UpdateAsync<T>(id, seen, what, isOne, (_, row) =>
        {
            change(row);
            return Task.CompletedTask;
        }, ct);

    /// <summary>The same, for a change that reads or changes more than the record itself.</summary>
    public async Task<T> UpdateAsync<T>(int id, Timestamp? seen, string what, Func<T, bool> isOne, Func<FeedingContext, T, Task> change, CancellationToken ct) where T : class, IRecord
    {
        if (seen is null)
        {
            var problems = new Problems();
            problems.Add("update_time", "Send the update_time it was read with.");
            problems.ThrowIfAny();
        }

        return await ChangeAsync<T>(id, what, isOne, async (db, row) =>
        {
            if (Version(row) != seen!.ToDateTime()) throw Problems.Changed();
            await change(db, row);
            return true;
        }, ct);
    }

    /// <summary>Changes a record whatever it is now. <paramref name="change"/> says whether there was anything to do.</summary>
    public async Task<T> ChangeAsync<T>(int id, string what, Func<T, bool> isOne, Func<T, bool> change, CancellationToken ct, bool evenDeleted = false) where T : class, IRecord =>
        await ChangeAsync<T>(id, what, isOne, (_, row) => Task.FromResult(change(row)), ct, evenDeleted);

    public async Task<T> ChangeAsync<T>(int id, string what, Func<T, bool> isOne, Func<FeedingContext, T, Task<bool>> change, CancellationToken ct, bool evenDeleted = false) where T : class, IRecord
    {
        await using (var db = await contexts.CreateDbContextAsync(ct))
        await using (var held = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null) // During a turn it's the turn's.
        {
            await HoldAsync<T>(db, id, ct);
            // Read once it's held: whoever had it may have changed it.
            var rows = evenDeleted ? db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]) : db.Set<T>();
            var row = await rows.FirstOrDefaultAsync(e => e.Id == id, ct);
            if (row is null || !isOne(row)) throw Problems.NotFound(what);
            if (!await change(db, row)) return row;
            row.UpdatedAt = After(row, Now);
            await db.SaveChangesAsync(ct);
            if (held is not null) await held.CommitAsync(ct);
        }

        await changes.NotifyDataChanged();
        return await GetAsync(id, what, isOne, ct, evenDeleted: true);
    }

    /// <summary>Deleted or not, so that a change waits for whoever is deleting it or bringing it back.</summary>
    private static async Task HoldAsync<T>(FeedingContext db, int id, CancellationToken ct) where T : class, IRecord
    {
        var row = db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]).Where(r => r.Id == id);
        if (typeof(T).IsAssignableTo(typeof(IOfABaby)))
        {
            // Fails when the work doesn't say whose it is, or is everyone's.
            var baby = WhoseRecords.Baby;
            row = row.Where(r => EF.Property<int>(r, nameof(IOfABaby.BabyId)) == baby);
        }

        _ = await row.ForUpdate().Select(r => r.Id).ToListAsync(ct);
    }

    /// <summary>Always later than it was, whatever the clock does.</summary>
    public static DateTime After(IRecord row, DateTime now) => now > Version(row).AddMicroseconds(1) ? now : Version(row).AddMicroseconds(1);

    public static DateTime Version(IRecord row) => row.UpdatedAt ?? row.CreatedAt;
}

internal static class Contract
{
    public static Timestamp ToTimestamp(this DateTime utc) => Timestamp.FromDateTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
}
