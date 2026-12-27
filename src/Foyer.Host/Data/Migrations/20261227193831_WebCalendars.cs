using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227193831_WebCalendars : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "address",
            schema: "home",
            table: "calendars",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "problem",
            schema: "home",
            table: "calendars",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "address",
            schema: "home",
            table: "calendars");

        migrationBuilder.DropColumn(
            name: "problem",
            schema: "home",
            table: "calendars");
    }
}
