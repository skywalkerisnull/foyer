using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102051243_RunsFoyer : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "runs_foyer",
            schema: "accounts",
            table: "accounts",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "runs_foyer",
            schema: "accounts",
            table: "accounts");
    }
}
