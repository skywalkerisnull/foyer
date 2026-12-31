using Microsoft.EntityFrameworkCore;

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

    private static void Started(DbContext db)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("A turn is held until a transaction ends, and there isn't one.");
    }
}
