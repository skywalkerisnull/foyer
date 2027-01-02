using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102071138_WhereSignedIn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "device",
            schema: "accounts",
            table: "sessions",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<byte[]>(
            name: "known_by",
            schema: "accounts",
            table: "sessions",
            type: "bytea",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "device",
            schema: "accounts",
            table: "sessions");

        migrationBuilder.DropColumn(
            name: "known_by",
            schema: "accounts",
            table: "sessions");
    }
}
