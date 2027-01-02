using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>What's one of a kind in a home, and the indexes that find its rows, with the home first. And the index that finds the other side of a transfer, which now has those that went straight through an account as well.</summary>
[CopiesFit(true, because: "it changes only indexes, and a copy is of one home, in which nothing is there twice")]
public partial class _20270102060331_KeptApartIndexed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.IndexTheHome("prospera", _20270102060036_KeptApart.Tables);
        migrationBuilder.Sql("CREATE INDEX \"IX_transactions_amount_cents_date\" ON transactions (household_id, amount_cents, date) WHERE transfer_account_id IS NULL");
        // An account's balance comes from this one alone, and it's now asked for with the home. The version before uses it as it did.
        migrationBuilder.DropIndex(name: "IX_transactions_account_id_date_id", table: "transactions");
        migrationBuilder.Sql("CREATE INDEX \"IX_transactions_account_id_date_id\" ON transactions (account_id, date DESC, id) INCLUDE (amount_cents, household_id)");
        // Undoing an import deletes thousands of transactions, and for each of them these are looked through. The home alone is no help there, and before there are statistics PostgreSQL may take that index all the same.
        foreach (var table in new[] { "feed_ids", "import_answers", "import_recognised" })
        {
            migrationBuilder.DropIndex(name: $"IX_{table}_home", table: table);
            migrationBuilder.CreateIndex(name: $"IX_{table}_home", table: table, columns: ["household_id", "transaction_id"]);
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.TakeIndexesAway("prospera", _20270102060036_KeptApart.Tables);
        migrationBuilder.DropIndex(name: "IX_transactions_amount_cents_date", table: "transactions");
        migrationBuilder.DropIndex(name: "IX_transactions_account_id_date_id", table: "transactions");
        migrationBuilder.Sql("CREATE INDEX \"IX_transactions_account_id_date_id\" ON transactions (account_id, date DESC, id) INCLUDE (amount_cents)");
    }
}
