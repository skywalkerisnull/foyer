using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "it adds only to the record of clearing, which is in no copy")]
public partial class _20261228234603_SavesOfAnotherHousehold : Migration
{
    /// <summary>The function this leaves, for a later migration's way back.</summary>
    internal static string AsItWas => Function("""
                IF TG_TABLE_NAME <> 'start_agains' AND EXISTS (SELECT 1 FROM start_agains WHERE done_at > now() AND done_at <= clock_timestamp()) THEN
                    RAISE EXCEPTION 'This began before Prospera was cleared or put back.' USING ERRCODE = 'ZH001';
                END IF;

            """);

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "done_at",
            table: "start_agains",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "clock_timestamp()");
        // A time still to come is from before the clock was put back, and would refuse every save until then.
        // At a transaction's first write, which is the one that waits while everything is cleared. The record of clearing itself is written by whoever clears.
        migrationBuilder.Sql(AsItWas);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(Function(""));
        migrationBuilder.DropColumn(
            name: "done_at",
            table: "start_agains");
    }

    /// <summary>As the migrations before left it, with <paramref name="refusal"/> before it counts. Replacing it forgets where it looks for its tables, so that is said again.</summary>
    private static string Function(string refusal) => $"""
        CREATE OR REPLACE FUNCTION household_moved() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            own integer;
        BEGIN
            IF current_setting('prospera.household_moved', true) = 'yes' THEN RETURN NULL; END IF;
        {refusal}
            SELECT slot INTO own FROM household_version ORDER BY slot LIMIT 1 FOR UPDATE SKIP LOCKED;
            UPDATE household_version SET moves = moves + 1 WHERE slot = coalesce(own, 1);
            PERFORM set_config('prospera.household_moved', 'yes', true);
            RETURN NULL;
        END
        $$;
        DO $$
        BEGIN
            EXECUTE format('ALTER FUNCTION household_moved() SET search_path = %I, pg_temp', current_schema());
        END
        $$;
        """;
}
