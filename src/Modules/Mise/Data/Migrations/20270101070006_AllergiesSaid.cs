using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101070006_AllergiesSaid : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "allergies_said",
            table: "people",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Somebody with an allergy has said so. Of the rest, nobody can tell "none" from "not asked", so setup asks.
        migrationBuilder.Sql("UPDATE people SET allergies_said = true WHERE cardinality(allergies) > 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "allergies_said",
            table: "people");
    }
}
