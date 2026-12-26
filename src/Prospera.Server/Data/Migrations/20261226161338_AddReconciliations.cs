using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226161338_AddReconciliations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "reconciliations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                statement_date = table.Column<DateOnly>(type: "date", nullable: false),
                closing_cents = table.Column<long>(type: "bigint", nullable: false),
                is_finished = table.Column<bool>(type: "boolean", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                value_before_cents = table.Column<long>(type: "bigint", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_reconciliations", x => x.id);
                table.ForeignKey(
                    name: "FK_reconciliations_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "reconciliation_ticks",
            columns: table => new
            {
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                reconciliation_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_reconciliation_ticks", x => x.transaction_id);
                table.ForeignKey(
                    name: "FK_reconciliation_ticks_reconciliations_reconciliation_id",
                    column: x => x.reconciliation_id,
                    principalTable: "reconciliations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_reconciliation_ticks_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_reconciliation_ticks_reconciliation_id",
            table: "reconciliation_ticks",
            column: "reconciliation_id");

        migrationBuilder.CreateIndex(
            name: "IX_reconciliations_account_id_statement_date",
            table: "reconciliations",
            columns: new[] { "account_id", "statement_date" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_reconciliations_open",
            table: "reconciliations",
            column: "account_id",
            unique: true,
            filter: "NOT is_finished");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "reconciliation_ticks");

        migrationBuilder.DropTable(
            name: "reconciliations");
    }
}
