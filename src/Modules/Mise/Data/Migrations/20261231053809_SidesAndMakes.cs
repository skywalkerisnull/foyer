using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261231053809_SidesAndMakes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps");

        migrationBuilder.AddColumn<decimal>(
            name: "makes_quantity",
            table: "recipes",
            type: "numeric(9,2)",
            precision: 9,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "makes_unit",
            table: "recipes",
            type: "character varying(100)",
            maxLength: 100,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<short>(
            name: "sides_offer",
            table: "recipes",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipes_sides_offer",
            table: "recipes",
            sql: "sides_offer BETWEEN 0 AND 2");

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps",
            sql: "timing_kind BETWEEN 1 AND 5 AND (timing_kind <> 2 OR timing_minutes BETWEEN 1 AND 1440) AND (timing_kind <> 3 OR (minutes_per_kg > 0 AND minutes_per_kg <= 600 AND plus_minutes BETWEEN 0 AND 1440)) AND (timing_kind <> 4 OR roast_stage BETWEEN 1 AND 3) AND (timing_kind <> 5 OR (wait_shortest >= 60 AND wait_shortest <= wait_minutes AND wait_minutes <= wait_longest AND wait_longest <= 40320 AND wait_place BETWEEN 0 AND 3))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_recipes_sides_offer",
            table: "recipes");

        migrationBuilder.DropCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps");

        migrationBuilder.DropColumn(
            name: "makes_quantity",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "makes_unit",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "sides_offer",
            table: "recipes");

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipe_steps_timing",
            table: "recipe_steps",
            sql: "timing_kind BETWEEN 1 AND 5 AND (timing_kind <> 2 OR timing_minutes BETWEEN 1 AND 1440) AND (timing_kind <> 3 OR (minutes_per_kg > 0 AND minutes_per_kg <= 600 AND plus_minutes BETWEEN 0 AND 1440)) AND (timing_kind <> 4 OR roast_stage BETWEEN 1 AND 3) AND (timing_kind <> 5 OR (wait_shortest >= 60 AND wait_shortest <= wait_minutes AND wait_minutes <= wait_longest AND wait_longest <= 40320 AND wait_place BETWEEN 0 AND 2))");
    }
}
