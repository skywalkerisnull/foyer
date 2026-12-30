using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "what was pending is in no copy, and an account without a list has none")]
public partial class _20261230024537_PendingPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "pending_read_at",
            table: "feed_accounts",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "feed_pending",
            columns: table => new
            {
                feed_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                place = table.Column<int>(type: "integer", nullable: false),
                feed_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_pending", x => new { x.feed_account_id, x.place });
                table.ForeignKey(
                    name: "FK_feed_pending_feed_accounts_feed_account_id",
                    column: x => x.feed_account_id,
                    principalTable: "feed_accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "feed_pending");

        migrationBuilder.DropColumn(
            name: "pending_read_at",
            table: "feed_accounts");
    }
}
