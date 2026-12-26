using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>
/// The number that every write moves on (see <see cref="HouseholdVersion"/>, which puts the trigger on each table at start-up).
/// It isn't part of the model, because nothing but the trigger writes it.
/// </summary>
public partial class _20261226100000_AddHouseholdVersion : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The version is the sum. A write moves on any row that no other write holds, so that writes never wait for each other here.
        migrationBuilder.Sql("CREATE TABLE household_version (slot integer PRIMARY KEY, moves bigint NOT NULL) WITH (fillfactor = 50);");
        migrationBuilder.Sql("INSERT INTO household_version (slot, moves) SELECT slot, 0 FROM generate_series(1, 32) slot;");
        // Once for each transaction. The setting goes with it, and with a savepoint that is rolled back, as the number does.
        migrationBuilder.Sql("""
            CREATE FUNCTION household_moved() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                own integer;
            BEGIN
                IF current_setting('prospera.household_moved', true) = 'yes' THEN RETURN NULL; END IF;
                SELECT slot INTO own FROM household_version ORDER BY slot LIMIT 1 FOR UPDATE SKIP LOCKED;
                UPDATE household_version SET moves = moves + 1 WHERE slot = coalesce(own, 1);
                PERFORM set_config('prospera.household_moved', 'yes', true);
                RETURN NULL;
            END
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION household_moved() CASCADE;");
        migrationBuilder.Sql("DROP TABLE household_version;");
    }
}
