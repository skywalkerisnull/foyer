using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102035451_KnownDevices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "devices",
            schema: "accounts",
            columns: table => new
            {
                hash = table.Column<byte[]>(type: "bytea", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_devices", x => x.hash);
                table.ForeignKey(
                    name: "FK_devices_accounts_account_id",
                    column: x => x.account_id,
                    principalSchema: "accounts",
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_devices_account_id",
            schema: "accounts",
            table: "devices",
            column: "account_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "devices",
            schema: "accounts");
    }
}
