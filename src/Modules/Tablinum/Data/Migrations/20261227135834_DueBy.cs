using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <inheritdoc />
public partial class _20261227135834_DueBy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "due_by_before",
            schema: "tablinum",
            table: "work",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "due_by",
            schema: "tablinum",
            table: "jobs",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "due_by_before",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropColumn(
            name: "due_by",
            schema: "tablinum",
            table: "jobs");
    }
}
