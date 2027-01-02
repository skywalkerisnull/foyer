using Microsoft.EntityFrameworkCore.Migrations;

namespace Foyer;

/// <summary>
/// Gives tables the home, for migrations (ADR-0028, step 6 of docs/design/homes-apart.md): the column, each foreign key and unique index again with the home in it, and indexes that begin with it. It finds the
/// keys and indexes in the database itself, so a migration names tables and nothing else. What's there already is passed over.
/// </summary>
/// <remarks>
/// Three migrations, one after the other: <see cref="AddTheHome"/>, <see cref="CheckTheHome"/>, <see cref="IndexTheHome"/>. Each is a transaction, and what one locks is let go at its end. The old keys stay beside
/// the new, as the version before needs them, until <see cref="DropOldKeys"/> in step 14. The model has the column (<see cref="HomesApart"/>) and not the keys: a new one takes its old one's name when that goes.
/// </remarks>
public static class KeepApart
{
    /// <summary>What the column is when nothing else is said: the home the question is for (<see cref="SaysTheHome"/>). None, and the row is refused.</summary>
    private const string Said = "nullif(current_setting('foyer.household', true), '')::uuid";

    /// <summary>For a name of up to 63 bytes, which is all PostgreSQL keeps.</summary>
    private static string Named(string name) => $"(CASE WHEN length({name}) > 58 THEN left({name}, 51) || '_' || left(md5({name}), 6) ELSE {name} END || '_home')";

    /// <summary>The names of some of a table's columns, in the order they're given. Cast, or "= ANY" of it would look for an array among its rows.</summary>
    private static string Columns(string table, string numbers) => $"(SELECT array_agg(a.attname::text ORDER BY k.i) FROM unnest({numbers}) WITH ORDINALITY k(n, i) JOIN pg_attribute a ON a.attrelid = {table} AND a.attnum = k.n)::text[]";

    private static string List(string names, string row = "%I") => $"(SELECT string_agg(format('{row}', x), ', ' ORDER BY i) FROM unnest({names}) WITH ORDINALITY u(x, i))";

    private static string HasHome(string table) => $"EXISTS (SELECT 1 FROM pg_attribute h WHERE h.attrelid = {table} AND h.attname = 'household_id' AND h.attnotnull AND NOT h.attisdropped)";

    /// <summary>A foreign key "o" without the home, and "n", the same with it.</summary>
    private const string SameKey = """
        n.contype = 'f' AND n.conrelid = o.conrelid AND n.confrelid = o.confrelid AND n.conkey[1] = (SELECT attnum FROM pg_attribute WHERE attrelid = o.conrelid AND attname = 'household_id') AND n.conkey[2:] = o.conkey AND n.confkey[2:] = o.confkey
        """;

    /// <summary>Whether a column "a" of a table "c" is somebody's id, which no two homes have the same: a uuid, a number the database counts, or what points at one. One that's written out in the table isn't.</summary>
    private const string IsId = """
        ((a.atttypid = 'uuid'::regtype OR a.attidentity <> ''
            OR EXISTS (SELECT 1 FROM pg_constraint f JOIN pg_attribute fa ON fa.attrelid = f.confrelid AND fa.attnum = ANY (f.confkey) WHERE f.contype = 'f' AND f.conrelid = c.oid AND a.attnum = ANY (f.conkey) AND fa.attidentity <> ''))
          AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.contype = 'c' AND k.conrelid = c.oid AND a.attnum = ANY (k.conkey) AND pg_get_constraintdef(k.oid) ~ ('\(' || quote_ident(a.attname) || ' = [^=]*(''|\m[0-9])|(''[^'']*''(::\w+)?|\m[0-9]+) = ' || quote_ident(a.attname) || '\M'))
          AND NOT EXISTS (SELECT 1 FROM pg_attrdef d WHERE d.adrelid = c.oid AND d.adnum = a.attnum AND pg_get_expr(d.adbin, d.adrelid) ~ '^(''[^'']*''::|[0-9]+$)'))
        """;

    /// <summary>Whether a unique index "i" of "c" keeps homes apart by an id that's in it.</summary>
    internal const string HasId = $"""
        (i.indexprs IS NULL AND EXISTS (SELECT 1 FROM unnest(i.indkey::int2[]) k JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k WHERE a.attname <> 'household_id' AND (a.attnotnull OR NOT i.indnullsnotdistinct) AND {IsId}))
        """;

    /// <summary>What an index is, without its name; and the same with the home first.</summary>
    private static string Of(string index) => $"substring(pg_get_indexdef({index}) FROM ' USING .*$')";
    private static string WithHome(string of) => $"regexp_replace({of}, '^( USING \\w+ \\()', '\\1household_id, ')";

    private static string Do(string schema, string[] tables, string work)
    {
        foreach (var name in tables.Append(schema)) if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw new ArgumentException($"'{name}' isn't the name of a table. Say it without its schema.", nameof(tables));
        if (tables.Length == 0) throw new ArgumentException("Which tables?", nameof(tables));
        return $"""
            SET LOCAL lock_timeout = '5s';
            DO $keep$
            DECLARE ours oid[]; r record; homes int; one uuid; given text;
            BEGIN
                SELECT array_agg(to_regclass(format('%I.%I', '{schema}', t))::oid) INTO ours FROM unnest('{"{"}{string.Join(',', tables)}{"}"}'::text[]) t;
                IF array_position(ours, NULL) IS NOT NULL THEN RAISE EXCEPTION 'Not every one of these is a table of {schema}: {string.Join(", ", tables)}'; END IF;
            {work}
            END $keep$;
            SET LOCAL lock_timeout = DEFAULT;
            """;
    }

    /// <summary>
    /// The first migration: <c>household_id</c>, with the one home's id as its default, so that the version before, which doesn't know of it, writes rows that are right. Then each foreign key again with the home, not
    /// checked for the rows there are. Also those of other tables that point at these, where they have the home by now. A table that points at one without the home (the installation's) keeps the key it has.
    /// </summary>
    public static void AddTheHome(this MigrationBuilder migration, string schema, params string[] tables) => migration.Sql(Do(schema, tables, $"""
            IF to_regclass('home.households') IS NOT NULL THEN EXECUTE 'SELECT count(*), min(id::text)::uuid FROM home.households' INTO homes, one; END IF;
            IF homes > 1 THEN RAISE EXCEPTION 'There is more than one home, so it is not known whose these rows are.'; END IF;
            -- With no home yet there are no rows either: the tables have just been made.
            given := CASE WHEN one IS NULL THEN '{Said.Replace("'", "''", StringComparison.Ordinal)}' ELSE quote_literal(one) || '::uuid' END;
            FOR r IN SELECT c AS of FROM unnest(ours) c WHERE NOT EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = c AND attname = 'household_id' AND NOT attisdropped) LOOP
                EXECUTE format('ALTER TABLE %s ADD COLUMN household_id uuid NOT NULL DEFAULT %s', r.of::regclass, given);
            END LOOP;
            {ForeignKeys}
        """));

    private static readonly string ForeignKeys = $"""
            FOR r IN SELECT o.conname, o.conrelid, o.confrelid, p.relname AS at, pn.nspname AS at_schema, {Columns("o.conrelid", "o.conkey")} AS cols, {Columns("o.confrelid", "o.confkey")} AS at_cols, o.confupdtype, o.confdeltype, o.confmatchtype,
                    {Columns("o.conrelid", "coalesce(o.confdelsetcols, o.conkey)")} AS clears, o.condeferrable, o.condeferred
                FROM pg_constraint o JOIN pg_class p ON p.oid = o.confrelid JOIN pg_namespace pn ON pn.oid = p.relnamespace
                WHERE o.contype = 'f' AND (o.conrelid = ANY (ours) OR o.confrelid = ANY (ours)) AND {HasHome("o.conrelid")} AND {HasHome("o.confrelid")}
                  AND NOT 'household_id' = ANY ({Columns("o.conrelid", "o.conkey")}) AND NOT EXISTS (SELECT 1 FROM pg_constraint n WHERE {SameKey})
                ORDER BY o.conrelid::regclass::text, o.conname
            LOOP
                IF r.confmatchtype = 'f' THEN RAISE EXCEPTION '% of % is MATCH FULL, which would want the home empty where the rest is.', r.conname, r.conrelid::regclass; END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = r.confrelid AND i.indisunique AND i.indpred IS NULL AND i.indexprs IS NULL AND i.indnkeyatts = i.indnatts
                    AND {Columns("i.indrelid", "i.indkey::int2[]")} = 'household_id'::text || r.at_cols) THEN
                    EXECUTE format('CREATE UNIQUE INDEX %I ON %s (household_id, %s)', {Named("'UX_' || r.at || '_' || array_to_string(r.at_cols, '_')")}, r.confrelid::regclass, {List("r.at_cols")});
                END IF;
                EXECUTE format('ALTER TABLE %s ADD CONSTRAINT %I FOREIGN KEY (household_id, %s) REFERENCES %s (household_id, %s) ON UPDATE %s ON DELETE %s%s NOT VALID', r.conrelid::regclass, {Named("r.conname")}, {List("r.cols")}, r.confrelid::regclass, {List("r.at_cols")},
                    CASE r.confupdtype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' ELSE 'NO ACTION' END,
                    -- Or it would clear the home as well.
                    CASE r.confdeltype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL (' || {List("r.clears")} || ')' ELSE 'SET DEFAULT (' || {List("r.clears")} || ')' END,
                    CASE WHEN r.condeferred THEN ' DEFERRABLE INITIALLY DEFERRED' WHEN r.condeferrable THEN ' DEFERRABLE' ELSE '' END);
            END LOOP;
        """;

    /// <summary>The second migration: the rows there are are checked against the new foreign keys, while others read and write.</summary>
    public static void CheckTheHome(this MigrationBuilder migration, string schema, params string[] tables) => migration.Sql(Do(schema, tables, $"""
            FOR r IN SELECT o.conname, o.conrelid FROM pg_constraint o WHERE o.contype = 'f' AND NOT o.convalidated AND (o.conrelid = ANY (ours) OR o.confrelid = ANY (ours))
                AND 'household_id' = ANY ({Columns("o.conrelid", "o.conkey")}) ORDER BY o.conrelid::regclass::text, o.conname
            LOOP
                EXECUTE format('ALTER TABLE %s VALIDATE CONSTRAINT %I', r.conrelid::regclass, r.conname);
            END LOOP;
        """));

    /// <summary>
    /// The third migration. Each unique key and index that two homes could both meet is made again with the home first. So is each other index, unless it begins with somebody's id that's always there: that finds the rows
    /// by itself. A table with no index that begins with the home gets one of the home alone. Only b-trees: what else there is, is the part's own to look at.
    /// </summary>
    public static void IndexTheHome(this MigrationBuilder migration, string schema, params string[] tables) => migration.Sql(Do(schema, tables, $"""
            FOR r IN SELECT ic.relname, i.indrelid, i.indisunique, i.indimmediate, {Of("i.indexrelid")} AS of
                FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_am am ON am.oid = ic.relam
                WHERE c.oid = ANY (ours) AND am.amname = 'btree' AND NOT EXISTS (SELECT 1 FROM pg_attribute h WHERE h.attrelid = c.oid AND h.attnum = ANY (i.indkey::int2[]) AND h.attname = 'household_id')
                  AND CASE WHEN i.indisunique THEN NOT {HasId} ELSE NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attnum = i.indkey[0] AND a.attnotnull AND {IsId}) END
                  AND NOT EXISTS (SELECT 1 FROM pg_index n WHERE n.indrelid = c.oid AND n.indisunique = i.indisunique AND {Of("n.indexrelid")} = {WithHome(Of("i.indexrelid"))})
                ORDER BY c.oid::regclass::text, ic.relname
            LOOP
                IF NOT r.indimmediate THEN RAISE EXCEPTION '% of % is looked at only as a transaction ends, which an index is not: write its new one by hand.', r.relname, r.indrelid::regclass; END IF;
                EXECUTE format('CREATE %s INDEX %I ON %s%s', CASE WHEN r.indisunique THEN 'UNIQUE' ELSE '' END, {Named("r.relname")}, r.indrelid::regclass, {WithHome("r.of")});
            END LOOP;
            FOR r IN SELECT c.relname, c.oid FROM pg_class c WHERE c.oid = ANY (ours)
                AND NOT EXISTS (SELECT 1 FROM pg_index i JOIN pg_attribute h ON h.attrelid = c.oid AND h.attnum = i.indkey[0] WHERE i.indrelid = c.oid AND i.indpred IS NULL AND h.attname = 'household_id') ORDER BY c.relname
            LOOP
                EXECUTE format('CREATE INDEX %I ON %s (household_id)', {Named("'IX_' || r.relname")}, r.oid::regclass);
            END LOOP;
        """));

    /// <summary>
    /// For step 14, and for a table made after this step: the old foreign keys, unique keys and indexes go, each new one takes the name of its old one, as the model knows it by that, and a new row is the home's that's been
    /// said. The version from before the home can't write to these tables from then on.
    /// </summary>
    public static void DropOldKeys(this MigrationBuilder migration, string schema, params string[] tables) => migration.Sql(Do(schema, tables, $"""
            FOR r IN SELECT c AS of FROM unnest(ours) c LOOP EXECUTE format('ALTER TABLE %s ALTER COLUMN household_id SET DEFAULT {Said.Replace("'", "''", StringComparison.Ordinal)}', r.of::regclass); END LOOP;
            FOR r IN SELECT o.conname AS old, n.conname AS new, o.conrelid FROM pg_constraint o JOIN pg_constraint n ON {SameKey} WHERE o.contype = 'f' AND n.convalidated AND (o.conrelid = ANY (ours) OR o.confrelid = ANY (ours)) LOOP
                EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', r.conrelid::regclass, r.old);
                EXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', r.conrelid::regclass, r.new, r.old);
            END LOOP;
            FOR r IN SELECT DISTINCT ON (i.indexrelid) i.indexrelid::regclass AS was, ic.relname AS old, nc.relname AS new, i.indrelid, ns.nspname, k.contype
                FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace ns ON ns.oid = c.relnamespace JOIN pg_class ic ON ic.oid = i.indexrelid
                JOIN pg_index n ON n.indrelid = c.oid AND n.indisunique = i.indisunique AND {Of("n.indexrelid")} = {WithHome(Of("i.indexrelid"))} JOIN pg_class nc ON nc.oid = n.indexrelid
                LEFT JOIN pg_constraint k ON k.conindid = i.indexrelid AND k.conrelid = c.oid AND k.contype IN ('p', 'u')
                WHERE c.oid = ANY (ours) AND NOT (i.indisunique AND {HasId})
            LOOP
                IF r.contype IS NULL THEN
                    EXECUTE format('DROP INDEX %s', r.was);
                    EXECUTE format('ALTER INDEX %I.%I RENAME TO %I', r.nspname, r.new, r.old);
                ELSE
                    EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', r.indrelid::regclass, r.old);
                    EXECUTE format('ALTER TABLE %s ADD CONSTRAINT %I %s USING INDEX %I', r.indrelid::regclass, r.old, CASE r.contype WHEN 'p' THEN 'PRIMARY KEY' ELSE 'UNIQUE' END, r.new);
                END IF;
            END LOOP;
        """));

    /// <summary>All of it at once, for tables made in the same migration: nobody has them open and no version before knows them.</summary>
    public static void KeepNewTablesApart(this MigrationBuilder migration, string schema, params string[] tables)
    {
        migration.AddTheHome(schema, tables);
        migration.CheckTheHome(schema, tables);
        migration.IndexTheHome(schema, tables);
        migration.DropOldKeys(schema, tables);
    }

    /// <summary>For a migration's way back, of <see cref="AddTheHome"/>: the column, and with it every key and index that has it. Not after <see cref="DropOldKeys"/>, and not for a table that had the column before.</summary>
    public static void TakeTheHomeAway(this MigrationBuilder migration, string schema, params string[] tables) => migration.Sql(Do(schema, tables, """
            FOR r IN SELECT c AS of FROM unnest(ours) c LOOP EXECUTE format('ALTER TABLE %s DROP COLUMN household_id CASCADE', r.of::regclass); END LOOP;
        """));

    /// <summary>For a migration's way back, of <see cref="IndexTheHome"/>.</summary>
    public static void TakeIndexesAway(this MigrationBuilder migration, string schema, params string[] tables) => migration.Sql(Do(schema, tables, """
            FOR r IN SELECT i.indexrelid::regclass AS of FROM pg_index i JOIN pg_class ic ON ic.oid = i.indexrelid WHERE i.indrelid = ANY (ours) AND ic.relname LIKE '%\_home' AND ic.relname NOT LIKE 'UX\_%'
                -- A table may itself be called so.
                AND i.indkey[0] = (SELECT attnum FROM pg_attribute WHERE attrelid = i.indrelid AND attname = 'household_id') AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conindid = i.indexrelid) LOOP EXECUTE format('DROP INDEX %s', r.of); END LOOP;
        """));
}
