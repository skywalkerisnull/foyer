using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225111659_AddRecurring : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "recurring_items",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                other_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                varies = table.Column<bool>(type: "boolean", nullable: false),
                frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                first_due = table.Column<DateOnly>(type: "date", nullable: false),
                last_due = table.Column<DateOnly>(type: "date", nullable: true),
                match_text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recurring_items", x => x.id);
                table.CheckConstraint("ck_recurring_items_last_due", "last_due >= first_due");
                table.CheckConstraint("ck_recurring_items_match_text", "match_text <> ''");
                table.CheckConstraint("ck_recurring_items_recur", "frequency <> 'Once'");
                table.CheckConstraint("ck_recurring_items_sign", "CASE kind WHEN 'Income' THEN amount_cents > 0 WHEN 'Bill' THEN amount_cents < 0 ELSE amount_cents <> 0 END");
                table.CheckConstraint("ck_recurring_items_transfer_has_other_account", "(kind = 'Transfer') = (other_account_id IS NOT NULL) AND (kind = 'Transfer') = (category_id IS NULL)");
                table.CheckConstraint("ck_recurring_items_two_accounts", "other_account_id <> account_id");
                table.ForeignKey(
                    name: "FK_recurring_items_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_recurring_items_accounts_other_account_id",
                    column: x => x.other_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_recurring_items_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_recurring_items_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "recurring_exceptions",
            columns: table => new
            {
                item_id = table.Column<Guid>(type: "uuid", nullable: false),
                due = table.Column<DateOnly>(type: "date", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                transaction_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recurring_exceptions", x => new { x.item_id, x.due });
                table.CheckConstraint("ck_recurring_exceptions_paid_by_one", "(kind = 'PaidBy') = (transaction_id IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_recurring_exceptions_recurring_items_item_id",
                    column: x => x.item_id,
                    principalTable: "recurring_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_recurring_exceptions_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_recurring_exceptions_transaction_id",
            table: "recurring_exceptions",
            column: "transaction_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_recurring_items_account_id",
            table: "recurring_items",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_recurring_items_category_id",
            table: "recurring_items",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "IX_recurring_items_other_account_id",
            table: "recurring_items",
            column: "other_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_recurring_items_person_id",
            table: "recurring_items",
            column: "person_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "recurring_exceptions");

        migrationBuilder.DropTable(
            name: "recurring_items");
    }
}
