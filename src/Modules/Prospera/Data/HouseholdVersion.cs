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

    /// <summary>What its function refuses the first write of a transaction with that began before Prospera was last cleared or something was put back.</summary>
    public const string AnotherHousehold = "ZH001";

    /// <summary>
    /// The tables that don't count, which nothing remembered may read. Only for one that is written whenever something is asked, so
    /// that nothing would ever stay remembered.
    /// </summary>
    public static readonly IReadOnlyList<string> LeftOut =
    [
        // The log of what AI assistants asked for: a row for every call, those for a forecast too.
        "assistant_calls",
        // Whom Prospera has reminded of which bill: written by its rounds, and nothing anyone sees goes by it.
        "bill_reminders",
        // Whose turn it is to fetch from a bank, and when it may next be asked: written every few seconds while a feed is read. What was fetched is in tables that count.
        "feed_paces",
        "feed_turns",
        // What somebody was told when an assistant asked to add a rule: a write for each question.
        "rule_counts",
        // Which forms were sent: two writes for each, besides what the form itself changes.
        "sent_forms",
    ];

    /// <summary>
    /// Puts the trigger on each table that hasn't got it. It runs at each start, after the migrations, so a table that one of them
    /// adds is watched before anything reads it. The version's own table, the list of migrations and <see cref="LeftOut"/> don't get it;
    /// one that had it before it was left out loses it.
    /// </summary>
#pragma warning disable EF1002 // Every name is written in this file, and a DO block takes no parameters.
    public static Task WatchEveryTableAsync(ProsperaDbContext db, CancellationToken ct = default) => db.Database.ExecuteSqlRawAsync($"""
        DO $$
        DECLARE
            watched regclass;
        BEGIN
            FOR watched IN
                SELECT c.oid FROM pg_class c JOIN pg_class own ON own.oid = 'household_version'::regclass
                WHERE c.relkind = 'r' AND c.relnamespace = own.relnamespace AND c.oid <> own.oid AND c.relname <> '__EFMigrationsHistory' AND c.relname NOT IN ({Names})
                    AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid = c.oid AND t.tgname = '{Trigger}')
            LOOP
                EXECUTE format('CREATE TRIGGER {Trigger} AFTER INSERT OR UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION household_moved()', watched);
                EXECUTE format('CREATE TRIGGER {Trigger}_all AFTER TRUNCATE ON %s FOR EACH STATEMENT EXECUTE FUNCTION household_moved()', watched);
            END LOOP;
            FOR watched IN
                SELECT c.oid FROM pg_class c JOIN pg_class own ON own.oid = 'household_version'::regclass JOIN pg_trigger t ON t.tgrelid = c.oid
                WHERE c.relnamespace = own.relnamespace AND c.relname IN ({Names}) AND t.tgname = '{Trigger}'
            LOOP
                EXECUTE format('DROP TRIGGER {Trigger} ON %s', watched);
                EXECUTE format('DROP TRIGGER IF EXISTS {Trigger}_all ON %s', watched);
            END LOOP;
        END
        $$;
        """, ct);
#pragma warning restore EF1002

    private static string Names => string.Join(", ", LeftOut.Select(name => $"'{name}'"));

    /// <summary>
    /// The version as a transaction or a single statement sees it. A database that is put back from a copy, which could count to the
    /// same number again, has a table or a start of its own.
    /// </summary>
    public static Task<string> ReadAsync(ProsperaDbContext db, CancellationToken ct) => db.Database.SqlQueryRaw<string>(
        """SELECT sum(moves) || '/' || min(tableoid::bigint) || '/' || pg_postmaster_start_time() AS "Value" FROM household_version""").SingleAsync(ct);
}
