using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225112015_AddSplits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "is_split",
            table: "transactions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "transaction_splits",
            columns: table => new
            {
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                part = table.Column<int>(type: "integer", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_transaction_splits", x => new { x.transaction_id, x.part });
                table.CheckConstraint("ck_transaction_splits_amount", "amount_cents <> 0");
                table.ForeignKey(
                    name: "FK_transaction_splits_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_transaction_splits_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_transactions_split_has_no_category",
            table: "transactions",
            sql: "NOT is_split OR (category_id IS NULL AND transfer_id IS NULL AND transfer_account_id IS NULL)");

        migrationBuilder.CreateIndex(
            name: "IX_transaction_splits_category_id",
            table: "transaction_splits",
            column: "category_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "transaction_splits");

        migrationBuilder.DropCheckConstraint(
            name: "ck_transactions_split_has_no_category",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "is_split",
            table: "transactions");
    }
}
