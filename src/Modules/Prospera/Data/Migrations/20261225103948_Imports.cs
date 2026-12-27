using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225103948_Imports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account_csv_mappings",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                csv_has_header = table.Column<bool>(type: "boolean", nullable: false),
                csv_date_column = table.Column<int>(type: "integer", nullable: false),
                csv_description_column = table.Column<int>(type: "integer", nullable: false),
                csv_amount_column = table.Column<int>(type: "integer", nullable: true),
                csv_debit_column = table.Column<int>(type: "integer", nullable: true),
                csv_credit_column = table.Column<int>(type: "integer", nullable: true),
                csv_balance_column = table.Column<int>(type: "integer", nullable: true),
                csv_date_format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                csv_flip_signs = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_csv_mappings", x => x.account_id);
                table.ForeignKey(
                    name: "FK_account_csv_mappings_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "imports",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: true),
                csv_has_header = table.Column<bool>(type: "boolean", nullable: true),
                csv_date_column = table.Column<int>(type: "integer", nullable: true),
                csv_description_column = table.Column<int>(type: "integer", nullable: true),
                csv_amount_column = table.Column<int>(type: "integer", nullable: true),
                csv_debit_column = table.Column<int>(type: "integer", nullable: true),
                csv_credit_column = table.Column<int>(type: "integer", nullable: true),
                csv_balance_column = table.Column<int>(type: "integer", nullable: true),
                csv_date_format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                csv_flip_signs = table.Column<bool>(type: "boolean", nullable: true),
                previous_opening_date = table.Column<DateOnly>(type: "date", nullable: true),
                previous_opening_balance_cents = table.Column<long>(type: "bigint", nullable: true),
                new_opening_date = table.Column<DateOnly>(type: "date", nullable: true),
                new_opening_balance_cents = table.Column<long>(type: "bigint", nullable: true),
                saved_count = table.Column<int>(type: "integer", nullable: false),
                already_imported_count = table.Column<int>(type: "integer", nullable: false),
                duplicates_left_out_count = table.Column<int>(type: "integer", nullable: false),
                problem_count = table.Column<int>(type: "integer", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_imports", x => x.id);
                table.CheckConstraint("ck_imports_only_drafts_have_content", "(content IS NOT NULL) = (state = 'Draft')");
                table.CheckConstraint("ck_imports_opening_whole", "num_nulls(previous_opening_date, previous_opening_balance_cents, new_opening_date, new_opening_balance_cents) IN (0, 4)");
                table.ForeignKey(
                    name: "FK_imports_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_transactions_import_id",
            table: "transactions",
            column: "import_id",
            filter: "import_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_imports_account_id",
            table: "imports",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_imports_created_at",
            table: "imports",
            column: "created_at",
            filter: "state = 'Draft'");

        migrationBuilder.AddForeignKey(
            name: "FK_transactions_imports_import_id",
            table: "transactions",
            column: "import_id",
            principalTable: "imports",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_transactions_imports_import_id",
            table: "transactions");

        migrationBuilder.DropTable(
            name: "account_csv_mappings");

        migrationBuilder.DropTable(
            name: "imports");

        migrationBuilder.DropIndex(
            name: "IX_transactions_import_id",
            table: "transactions");
    }
}
