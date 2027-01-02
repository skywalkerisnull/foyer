using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102070000_Replaces : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "replaces",
            schema: "accounts",
            table: "one_time_codes",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "replaces",
            schema: "accounts",
            table: "one_time_codes");
    }
}
