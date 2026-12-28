using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261228180719_CookKeepsItsOven : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "air_fryer_heats",
            table: "cook_sessions",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "oven_heats",
            table: "cook_sessions",
            type: "integer",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "air_fryer_heats",
            table: "cook_sessions");

        migrationBuilder.DropColumn(
            name: "oven_heats",
            table: "cook_sessions");
    }
}
