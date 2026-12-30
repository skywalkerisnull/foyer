using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261230073928_MultiDayCooking : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps");

        migrationBuilder.AddColumn<string>(
            name: "part_name",
            table: "recipe_steps",
            type: "character varying(60)",
            maxLength: 60,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<int>(
            name: "wait_longest",
            table: "recipe_steps",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "wait_minutes",
            table: "recipe_steps",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<short>(
            name: "wait_place",
            table: "recipe_steps",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<int>(
            name: "wait_shortest",
            table: "recipe_steps",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "part_started_at",
            table: "cook_sessions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "start_part",
            table: "cook_sessions",
            type: "smallint",
            nullable: false,
            defaultValue: (short)1);

        migrationBuilder.CreateTable(
            name: "meal_entry_parts",
            columns: table => new
            {
                entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<short>(type: "smallint", nullable: false),
                start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                done_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_meal_entry_parts", x => new { x.entry_id, x.number });
                table.CheckConstraint("ck_meal_entry_parts_number", "number >= 1");
                table.ForeignKey(
                    name: "FK_meal_entry_parts_meal_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_meal_entry_parts_people_done_by",
                    column: x => x.done_by,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps",
            sql: "timing_kind BETWEEN 1 AND 5 AND (timing_kind <> 2 OR timing_minutes BETWEEN 1 AND 1440) AND (timing_kind <> 3 OR (minutes_per_kg > 0 AND minutes_per_kg <= 600 AND plus_minutes BETWEEN 0 AND 1440)) AND (timing_kind <> 4 OR roast_stage BETWEEN 1 AND 3) AND (timing_kind <> 5 OR (wait_shortest >= 60 AND wait_shortest <= wait_minutes AND wait_minutes <= wait_longest AND wait_longest <= 40320 AND wait_place BETWEEN 0 AND 2))");

        migrationBuilder.CreateIndex(
            name: "IX_meal_entry_parts_done_by",
            table: "meal_entry_parts",
            column: "done_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "meal_entry_parts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "part_name",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "wait_longest",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "wait_minutes",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "wait_place",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "wait_shortest",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "part_started_at",
            table: "cook_sessions");

        migrationBuilder.DropColumn(
            name: "start_part",
            table: "cook_sessions");

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps",
            sql: "timing_kind BETWEEN 1 AND 4 AND (timing_kind <> 2 OR timing_minutes BETWEEN 1 AND 1440) AND (timing_kind <> 3 OR (minutes_per_kg > 0 AND minutes_per_kg <= 600 AND plus_minutes BETWEEN 0 AND 1440)) AND (timing_kind <> 4 OR roast_stage BETWEEN 1 AND 3)");
    }
}
