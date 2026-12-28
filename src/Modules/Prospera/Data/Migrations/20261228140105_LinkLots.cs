using Prospera.Server.StartAgain;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy has no lots, and a transaction without one is one that can't be undone together")]
public partial class _20261228140105_LinkLots : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "link_lot_id",
            table: "transactions",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "link_lots",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_link_lots", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_transactions_link_lot_id",
            table: "transactions",
            column: "link_lot_id",
            filter: "link_lot_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_link_lots_at",
            table: "link_lots",
            column: "at");

        migrationBuilder.AddForeignKey(
            name: "FK_transactions_link_lots_link_lot_id",
            table: "transactions",
            column: "link_lot_id",
            principalTable: "link_lots",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_transactions_link_lots_link_lot_id",
            table: "transactions");

        migrationBuilder.DropTable(
            name: "link_lots");

        migrationBuilder.DropIndex(
            name: "IX_transactions_link_lot_id",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "link_lot_id",
            table: "transactions");
    }
}
