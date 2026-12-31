using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261231060432_RecipeAmounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "amounts",
            table: "recipes",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipes_amounts",
            table: "recipes",
            sql: "amounts BETWEEN 0 AND 2");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_recipes_amounts",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "amounts",
            table: "recipes");
    }
}
