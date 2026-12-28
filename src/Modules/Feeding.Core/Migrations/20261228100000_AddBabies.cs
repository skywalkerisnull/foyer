using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Feeding.Migrations;

/// <summary>
/// Whose record each is. The only child there was becomes a row, and everything there is, deleted or not, is given to them. EF runs all of it
/// in one transaction, so what can't be given to a child leaves the database as it was.
/// </summary>
public partial class _20261228100000_AddBabies : Migration
{
    private static readonly string[] Theirs = ["FeedingEntries", "Measurements", "SleepSessions", "SolidFoodLogs", "MealLogs", "FoodReactions", "FoodPlans", "MedicationDoses", "Events", "ChatConversations", "ChartInsights"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Babies",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ClientId = table.Column<Guid>(type: "uuid", nullable: true),
                Name = table.Column<string>(type: "text", nullable: false),
                BirthDate = table.Column<DateOnly>(type: "date", nullable: true),
                Sex = table.Column<string>(type: "text", nullable: false),
                BirthWeightGrams = table.Column<decimal>(type: "numeric", nullable: true),
                BirthLengthCm = table.Column<decimal>(type: "numeric", nullable: true),
                Notes = table.Column<string>(type: "text", nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                PutAway = table.Column<bool>(type: "boolean", nullable: false),
                FormulaSettings = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Babies", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Babies_ClientId",
            table: "Babies",
            column: "ClientId",
            unique: true);

        // The profile was a setting, as JSON. One that's been read keeps its row under another name. One that can't be is left where it was, and
        // the child is blank: Feeding says so for as long as that row is there. Nothing saved, or saved empty, is only a blank child.
        migrationBuilder.Sql("""
            DO $$
            DECLARE kept record; p jsonb; formula text;
            BEGIN
                SELECT "Value", "CreatedAt", "UpdatedAt" INTO kept FROM "AppSettings" WHERE "Key" = 'BabyProfile';
                SELECT "Value" INTO formula FROM "AppSettings" WHERE "Key" = 'FormulaSettings';
                BEGIN
                    p := nullif(btrim(kept."Value", E' \t\r\n'), '')::jsonb;
                    IF p IS NULL OR p IN ('null', '{}') THEN
                        p := NULL;
                    ELSE
                        IF jsonb_typeof(p) <> 'object' OR NOT p ?| ARRAY['Name', 'DateOfBirth']
                            OR jsonb_typeof(p -> 'Name') NOT IN ('string', 'null') OR jsonb_typeof(p -> 'Notes') NOT IN ('string', 'null') OR jsonb_typeof(p -> 'Sex') NOT IN ('string', 'null')
                            OR jsonb_typeof(p -> 'BirthWeightGrams') NOT IN ('number', 'null') OR jsonb_typeof(p -> 'BirthHeightCm') NOT IN ('number', 'null')
                            OR jsonb_typeof(p -> 'DateOfBirth') NOT IN ('string', 'null') OR p ->> 'DateOfBirth' !~ '^\d{4}-\d{2}-\d{2}$' THEN
                            RAISE EXCEPTION 'Not a profile.';
                        END IF;
                        INSERT INTO "Babies" ("ClientId", "Name", "BirthDate", "Sex", "BirthWeightGrams", "BirthLengthCm", "Notes", "SortOrder", "PutAway", "FormulaSettings", "CreatedAt", "UpdatedAt", "IsDeleted")
                        VALUES (gen_random_uuid(), coalesce(p ->> 'Name', ''), (p ->> 'DateOfBirth')::date, coalesce(p ->> 'Sex', 'unspecified'), (p ->> 'BirthWeightGrams')::numeric, (p ->> 'BirthHeightCm')::numeric,
                            coalesce(p ->> 'Notes', ''), 0, false, formula, kept."CreatedAt", kept."UpdatedAt", false);
                        UPDATE "AppSettings" SET "Key" = 'BabyProfile.moved' WHERE "Key" = 'BabyProfile';
                    END IF;
                EXCEPTION WHEN raise_exception OR data_exception THEN
                    -- Never what's in it.
                    RAISE WARNING 'The profile of the baby could not be read.';
                    p := NULL;
                END;
                IF p IS NULL THEN
                    IF btrim(kept."Value", E' \t\r\n') IN ('', 'null', '{}') THEN UPDATE "AppSettings" SET "Key" = 'BabyProfile.moved' WHERE "Key" = 'BabyProfile'; END IF;
                    INSERT INTO "Babies" ("ClientId", "Name", "Sex", "Notes", "SortOrder", "PutAway", "FormulaSettings", "CreatedAt", "IsDeleted")
                    VALUES (gen_random_uuid(), '', 'unspecified', '', 0, false, formula, now(), false);
                END IF;
                UPDATE "AppSettings" SET "Key" = 'FormulaSettings.moved' WHERE "Key" = 'FormulaSettings';
            END $$;
            """);

        foreach (var table in Theirs)
        {
            migrationBuilder.AddColumn<int>(name: "BabyId", table: table, type: "integer", nullable: true);
            migrationBuilder.Sql($"""UPDATE "{table}" SET "BabyId" = (SELECT "Id" FROM "Babies");""");
            // There's no default: a record that doesn't say whose it is can't be kept.
            migrationBuilder.AlterColumn<int>(name: "BabyId", table: table, type: "integer", nullable: false, oldClrType: typeof(int), oldType: "integer", oldNullable: true);
            migrationBuilder.AddForeignKey(name: $"FK_{table}_Babies_BabyId", table: table, column: "BabyId", principalTable: "Babies", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            if (table != "ChartInsights") migrationBuilder.CreateIndex(name: $"IX_{table}_BabyId", table: table, column: "BabyId");
        }

        migrationBuilder.DropIndex(name: "IX_ChartInsights_ChartKey_RangeKey", table: "ChartInsights");
        migrationBuilder.CreateIndex(name: "IX_ChartInsights_BabyId_ChartKey_RangeKey", table: "ChartInsights", columns: ["BabyId", "ChartKey", "RangeKey"], unique: true);
    }

    /// <summary>Which child each record is of has nowhere to go in the old shape, so it isn't taken away.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Restore the backup from before it instead.");
}
