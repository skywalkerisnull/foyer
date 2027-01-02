using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Foyer;

/// <summary>
/// One at a time for a piece of work that has no row of its own to hold, by a name such as "mise.coles-send". Kept until the transaction ends. A turn is the home's it's taken in, as its name is put in front (ADR-0028): two homes never
/// wait for each other. Without a home it fails.
/// </summary>
public static class TurnTaking
{
    public static Task TakeTurnAsync(this DbContext db, string name, CancellationToken ct) => TakeAsync(db, Mine(name), ct);

    /// <summary>
    /// The installation's own, which every home waits for. Only for what has to be done before any home is known, or once for all of them. Never in a request: there one home would hold up the others.
    /// </summary>
    public static Task TakeInstallationsTurnAsync(this DbContext db, string name, CancellationToken ct) => TakeAsync(db, "foyer/" + name, ct);

    private static Task TakeAsync(DbContext db, string key, CancellationToken ct)
    {
        Started(db);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    /// <summary>Beside others who only share it, and never beside one who has taken it.</summary>
    public static Task ShareTurnAsync(this DbContext db, string name, CancellationToken ct)
    {
        Started(db);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({Mine(name)}, 0))", ct);
    }

    /// <summary>Whether someone has taken it now.</summary>
    public static async Task<bool> IsTurnTakenAsync(this DbContext db, string name, CancellationToken ct)
    {
        // PostgreSQL shows a turn's number in two halves.
        var taken = db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 1 AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND (classid::bigint << 32 | objid::bigint) = hashtextextended({Mine(name)}, 0)) AS "Value"
            """);
        return await taken.SingleAsync(ct);
    }

    private static string Mine(string name) => $"{CurrentHome.Id:N}/{name}";

    /// <summary>The longest it waits for any row or turn, until the transaction ends. After that PostgreSQL gives up with <c>LockNotAvailable</c>.</summary>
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
