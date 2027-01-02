using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Foyer;

/// <summary>One at a time for a piece of work that has no row of its own to hold, by a name such as "mise.coles-send". Kept until the transaction ends.</summary>
public static class TurnTaking
{
    public static Task TakeTurnAsync(this DbContext db, string name, CancellationToken ct)
    {
        Started(db);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({name}, 0))", ct);
    }

    /// <summary>Beside others who only share it, and never beside one who has taken it.</summary>
    public static Task ShareTurnAsync(this DbContext db, string name, CancellationToken ct)
    {
        Started(db);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({name}, 0))", ct);
    }

    /// <summary>Whether someone has taken it now.</summary>
    public static async Task<bool> IsTurnTakenAsync(this DbContext db, string name, CancellationToken ct)
    {
        // PostgreSQL shows a turn's number in two halves.
        var taken = db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 1 AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND (classid::bigint << 32 | objid::bigint) = hashtextextended({name}, 0)) AS "Value"
            """);
        return await taken.SingleAsync(ct);
    }

    /// <summary>Holds a whole table until the transaction ends: others still read it, and nobody writes to it. For a rule about every row, where the row that would break it isn't there yet to hold.</summary>
    public static Task HoldTableAsync<T>(this DbContext db, CancellationToken ct) where T : class
    {
        Started(db);
        var type = db.Model.FindEntityType(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} isn't in {db.GetType().Name}.");
        var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(type.GetTableName() ?? throw new NotSupportedException($"{typeof(T).Name} isn't a table."), type.GetSchema());
#pragma warning disable EF1002 // The table's name, from the model.
        table = table.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal); // Not a parameter.
        return db.Database.ExecuteSqlRawAsync($"LOCK TABLE {table} IN SHARE ROW EXCLUSIVE MODE", ct);
#pragma warning restore EF1002
    }

    /// <summary>The longest it waits for any row, table or turn, until the transaction ends. After that PostgreSQL gives up with <c>LockNotAvailable</c>.</summary>
    public static Task WaitAtMostAsync(this DbContext db, TimeSpan longest, CancellationToken ct)
    {
        Started(db);
        // Nought would be for ever.
        ArgumentOutOfRangeException.ThrowIfLessThan(longest, TimeSpan.FromMilliseconds(1));
        var wait = ((int)longest.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        return db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {wait}, true)", ct);
    }

    private static void Started(DbContext db)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("A turn is held until a transaction ends, and there isn't one.");
    }
}
