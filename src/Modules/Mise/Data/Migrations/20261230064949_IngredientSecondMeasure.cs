using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261230064949_IngredientSecondMeasure : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "second_quantity",
            table: "recipe_ingredients",
            type: "numeric(12,4)",
            precision: 12,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "second_unit",
            table: "recipe_ingredients",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipe_ingredients_second",
            table: "recipe_ingredients",
            sql: "(second_quantity IS NULL AND second_unit = '') OR (second_quantity > 0 AND second_unit <> '' AND quantity IS NOT NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_recipe_ingredients_second",
            table: "recipe_ingredients");

        migrationBuilder.DropColumn(
            name: "second_quantity",
            table: "recipe_ingredients");

        migrationBuilder.DropColumn(
            name: "second_unit",
            table: "recipe_ingredients");
    }
}
