using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226153701_ImportFileFirst : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_imports_only_drafts_have_content",
            table: "imports");

        migrationBuilder.AlterColumn<Guid>(
            name: "account_id",
            table: "imports",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<string>(
            name: "account_match",
            table: "imports",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Chosen" /* every import there already is had its account chosen */);

        migrationBuilder.AddColumn<string>(
            name: "file_account_name",
            table: "imports",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "file_bank",
            table: "imports",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "file_bsb_print",
            table: "imports",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "file_ending_from_name",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "file_kind",
            table: "imports",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "file_last_four",
            table: "imports",
            type: "character varying(4)",
            maxLength: 4,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "file_number_print",
            table: "imports",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "filled_last_four",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "group_id",
            table: "imports",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "kept_count",
            table: "imports",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "mapping_chosen",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "mismatch_accepted",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "records_shared",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "removed_at",
            table: "imports",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "removed_by",
            table: "imports",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "removed_count",
            table: "imports",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "section",
            table: "imports",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "account_number_keys",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                protected_key = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_number_keys", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "account_numbers",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                number_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                bsb_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                key_id = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_numbers", x => new { x.account_id, x.number_print });
                table.ForeignKey(
                    name: "FK_account_numbers_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "import_answers",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                import_id = table.Column<Guid>(type: "uuid", nullable: false),
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                match_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                bank_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_answers", x => x.id);
                table.ForeignKey(
                    name: "FK_import_answers_imports_import_id",
                    column: x => x.import_id,
                    principalTable: "imports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_import_answers_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "import_files",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_files", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "import_given_ids",
            columns: table => new
            {
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                import_id = table.Column<Guid>(type: "uuid", nullable: false),
                bank_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_given_ids", x => x.transaction_id);
                table.ForeignKey(
                    name: "FK_import_given_ids_imports_import_id",
                    column: x => x.import_id,
                    principalTable: "imports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_import_given_ids_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "import_recognised",
            columns: table => new
            {
                import_id = table.Column<Guid>(type: "uuid", nullable: false),
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                as_date = table.Column<DateOnly>(type: "date", nullable: true),
                as_description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                as_bank_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_recognised", x => new { x.import_id, x.transaction_id });
                table.ForeignKey(
                    name: "FK_import_recognised_imports_import_id",
                    column: x => x.import_id,
                    principalTable: "imports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_import_recognised_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_imports_kept_ones_have_an_account",
            table: "imports",
            sql: "account_id IS NOT NULL OR state IN ('Draft', 'Discarded')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_imports_only_drafts_have_content",
            table: "imports",
            sql: "(content IS NULL OR state = 'Draft') AND (state <> 'Draft' OR content IS NOT NULL OR group_id IS NOT NULL)");

        migrationBuilder.CreateIndex(
            name: "IX_account_numbers_number_print",
            table: "account_numbers",
            column: "number_print");

        migrationBuilder.CreateIndex(
            name: "IX_import_answers_import_id",
            table: "import_answers",
            column: "import_id");

        migrationBuilder.CreateIndex(
            name: "IX_import_answers_transaction_id",
            table: "import_answers",
            column: "transaction_id");

        migrationBuilder.CreateIndex(
            name: "IX_import_given_ids_import_id",
            table: "import_given_ids",
            column: "import_id");

        migrationBuilder.CreateIndex(
            name: "IX_import_recognised_transaction_id",
            table: "import_recognised",
            column: "transaction_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_number_keys");

        migrationBuilder.DropTable(
            name: "account_numbers");

        migrationBuilder.DropTable(
            name: "import_answers");

        migrationBuilder.DropTable(
            name: "import_files");

        migrationBuilder.DropTable(
            name: "import_given_ids");

        migrationBuilder.DropTable(
            name: "import_recognised");

        migrationBuilder.DropCheckConstraint(
            name: "ck_imports_kept_ones_have_an_account",
            table: "imports");

        migrationBuilder.DropCheckConstraint(
            name: "ck_imports_only_drafts_have_content",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "account_match",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_account_name",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_bank",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_bsb_print",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_ending_from_name",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_kind",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_last_four",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "file_number_print",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "filled_last_four",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "group_id",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "kept_count",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "mapping_chosen",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "mismatch_accepted",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "records_shared",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "removed_at",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "removed_by",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "removed_count",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "section",
            table: "imports");

        migrationBuilder.AlterColumn<Guid>(
            name: "account_id",
            table: "imports",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_imports_only_drafts_have_content",
            table: "imports",
            sql: "(content IS NOT NULL) = (state = 'Draft')");
    }
}
