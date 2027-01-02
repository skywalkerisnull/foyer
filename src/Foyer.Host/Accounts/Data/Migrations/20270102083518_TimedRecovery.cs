using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102083518_TimedRecovery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "recovery_began",
            schema: "accounts",
            table: "accounts",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "recovery_left",
            schema: "accounts",
            table: "accounts",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "passwords_aside",
            schema: "accounts",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                hash = table.Column<string>(type: "text", nullable: false),
                says = table.Column<short>(type: "smallint", nullable: false),
                secret = table.Column<string>(type: "text", nullable: false),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_passwords_aside", x => x.account_id);
                table.ForeignKey(
                    name: "FK_passwords_aside_accounts_account_id",
                    column: x => x.account_id,
                    principalSchema: "accounts",
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "passwords_aside",
            schema: "accounts");

        migrationBuilder.DropColumn(
            name: "recovery_began",
            schema: "accounts",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "recovery_left",
            schema: "accounts",
            table: "accounts");
    }
}
