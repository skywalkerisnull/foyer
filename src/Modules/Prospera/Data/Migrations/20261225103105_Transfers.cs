using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225103105_Transfers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_transactions_amount_cents_date",
            table: "transactions",
            columns: new[] { "amount_cents", "date" },
            filter: "transfer_id IS NULL AND transfer_account_id IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_transactions_amount_cents_date",
            table: "transactions");
    }
}
