using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261231054613_RecipeEquipment : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "equipment",
            table: "recipes",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "equipment_found",
            table: "recipes",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipes_equipment",
            table: "recipes",
            sql: "equipment BETWEEN 0 AND 100 AND equipment_found BETWEEN 0 AND 100");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_recipes_equipment",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "equipment",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "equipment_found",
            table: "recipes");
    }
}
