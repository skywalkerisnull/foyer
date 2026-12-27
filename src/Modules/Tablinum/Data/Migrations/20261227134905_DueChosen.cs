using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <inheritdoc />
public partial class _20261227134905_DueChosen : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "due_chosen_before",
            schema: "tablinum",
            table: "work",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "due_chosen",
            schema: "tablinum",
            table: "jobs",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "due_chosen_before",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropColumn(
            name: "due_chosen",
            schema: "tablinum",
            table: "jobs");
    }
}
