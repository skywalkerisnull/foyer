using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225102516_Transactions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "categories",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                group_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                archived = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_categories", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "category_rules",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                match_text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_category_rules", x => x.id);
                table.CheckConstraint("ck_category_rules_match_text", "match_text <> ''");
                table.ForeignKey(
                    name: "FK_category_rules_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_category_rules_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "transactions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                match_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                categorised_by = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                import_id = table.Column<Guid>(type: "uuid", nullable: true),
                bank_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                occurrence = table.Column<int>(type: "integer", nullable: false),
                transfer_id = table.Column<Guid>(type: "uuid", nullable: true),
                transfer_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_transactions", x => x.id);
                table.CheckConstraint("ck_transactions_category_has_source", "(category_id IS NULL) = (categorised_by = 'None')");
                table.CheckConstraint("ck_transactions_one_transfer_form", "transfer_id IS NULL OR transfer_account_id IS NULL");
                table.CheckConstraint("ck_transactions_transfer_has_no_category", "category_id IS NULL OR (transfer_id IS NULL AND transfer_account_id IS NULL)");
                table.ForeignKey(
                    name: "FK_transactions_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_transactions_accounts_transfer_account_id",
                    column: x => x.transfer_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_transactions_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_category_rules_account_id",
            table: "category_rules",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_category_rules_category_id",
            table: "category_rules",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_account_id_bank_id",
            table: "transactions",
            columns: new[] { "account_id", "bank_id" },
            unique: true,
            filter: "bank_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_account_id_date_amount_cents_match_text_occurr~",
            table: "transactions",
            columns: new[] { "account_id", "date", "amount_cents", "match_text", "occurrence" },
            unique: true,
            filter: "bank_id IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_account_id_date_id",
            table: "transactions",
            columns: new[] { "account_id", "date", "id" },
            descending: new[] { false, true, false })
            .Annotation("Npgsql:IndexInclude", new[] { "amount_cents" });

        migrationBuilder.CreateIndex(
            name: "IX_transactions_category_id",
            table: "transactions",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_date_id",
            table: "transactions",
            columns: new[] { "date", "id" },
            descending: new[] { true, false });

        migrationBuilder.CreateIndex(
            name: "IX_transactions_transfer_account_id",
            table: "transactions",
            column: "transfer_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_transfer_id",
            table: "transactions",
            column: "transfer_id",
            filter: "transfer_id IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "category_rules");

        migrationBuilder.DropTable(
            name: "transactions");

        migrationBuilder.DropTable(
            name: "categories");
    }
}
