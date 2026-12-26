using Microsoft.EntityFrameworkCore;

namespace Prospera.Server.Data;

/// <summary>
/// A version of everything in the database. PostgreSQL moves it on inside each transaction that writes a row, whoever writes it
/// and however, so two reads that find one version saw the same records. A transaction that writes must be of the ordinary kind
/// (read committed), as they all are: a stricter one may be refused here when another commits first.
/// </summary>
internal static class HouseholdVersion
{
    /// <summary>The trigger that each table has. Emptying a table changes no single row, so that has one of its own.</summary>
    public const string Trigger = "household_moved";

    /// <summary>
    /// Puts the trigger on each table that hasn't got it. It runs at each start, after the migrations, so a table that one of them
    /// adds is watched before anything reads it. The version's own table and the list of migrations are left out.
    /// </summary>
    public static Task WatchEveryTableAsync(ProsperaDbContext db, CancellationToken ct = default) => db.Database.ExecuteSqlRawAsync($"""
        DO $$
        DECLARE
            watched regclass;
        BEGIN
            FOR watched IN
                SELECT c.oid FROM pg_class c JOIN pg_class own ON own.oid = 'household_version'::regclass
                WHERE c.relkind = 'r' AND c.relnamespace = own.relnamespace AND c.oid <> own.oid AND c.relname <> '__EFMigrationsHistory'
                    AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid = c.oid AND t.tgname = '{Trigger}')
            LOOP
                EXECUTE format('CREATE TRIGGER {Trigger} AFTER INSERT OR UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION household_moved()', watched);
                EXECUTE format('CREATE TRIGGER {Trigger}_all AFTER TRUNCATE ON %s FOR EACH STATEMENT EXECUTE FUNCTION household_moved()', watched);
            END LOOP;
        END
        $$;
        """, ct);

    /// <summary>
    /// The version as a transaction or a single statement sees it. A database that is put back from a copy, which could count to the
    /// same number again, has a table or a start of its own.
    /// </summary>
    public static Task<string> ReadAsync(ProsperaDbContext db, CancellationToken ct) => db.Database.SqlQueryRaw<string>(
        """SELECT sum(moves) || '/' || min(tableoid::bigint) || '/' || pg_postmaster_start_time() AS "Value" FROM household_version""").SingleAsync(ct);
}
