using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy has no bank feeds, and an import without one is a file's")]
public partial class _20261230005748_BankFeeds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "feed_account_id",
            table: "imports",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "feed_connections",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                added_by = table.Column<Guid>(type: "uuid", nullable: true),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                secret = table.Column<byte[]>(type: "bytea", nullable: true),
                limited_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                can_do_more = table.Column<bool>(type: "boolean", nullable: false),
                is_paused = table.Column<bool>(type: "boolean", nullable: false),
                trouble = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                listed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_connections", x => x.id);
                table.ForeignKey(
                    name: "FK_feed_connections_people_added_by",
                    column: x => x.added_by,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "feed_ids",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                feed_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                import_id = table.Column<Guid>(type: "uuid", nullable: false),
                gone_on = table.Column<DateOnly>(type: "date", nullable: true),
                said_date = table.Column<DateOnly>(type: "date", nullable: true),
                said_cents = table.Column<long>(type: "bigint", nullable: true),
                said_words = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                bank_date = table.Column<DateOnly>(type: "date", nullable: true),
                bank_cents = table.Column<long>(type: "bigint", nullable: true),
                bank_words = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_ids", x => new { x.account_id, x.feed_id });
                table.ForeignKey(
                    name: "FK_feed_ids_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_feed_ids_imports_import_id",
                    column: x => x.import_id,
                    principalTable: "imports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_feed_ids_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "feed_left_out",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                feed_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                payment = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                bank_words = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_left_out", x => new { x.account_id, x.feed_id });
                table.ForeignKey(
                    name: "FK_feed_left_out_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "feed_paces",
            columns: table => new
            {
                limited_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                next_call_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_paces", x => x.limited_by);
            });

        migrationBuilder.CreateTable(
            name: "feed_banks",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                ref_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                @ref = table.Column<byte[]>(name: "ref", type: "bytea", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                trouble = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                fix_at = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                approved_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_banks", x => x.id);
                table.ForeignKey(
                    name: "FK_feed_banks_feed_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "feed_connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "feed_turns",
            columns: table => new
            {
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                claimed_by = table.Column<Guid>(type: "uuid", nullable: true),
                claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                failures = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_turns", x => x.connection_id);
                table.ForeignKey(
                    name: "FK_feed_turns_feed_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "feed_connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "feed_accounts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                bank_id = table.Column<Guid>(type: "uuid", nullable: false),
                ref_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                @ref = table.Column<byte[]>(name: "ref", type: "bytea", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                last_four = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                number_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                bsb_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                is_our_currency = table.Column<bool>(type: "boolean", nullable: false),
                is_there = table.Column<bool>(type: "boolean", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                fetch_from = table.Column<DateOnly>(type: "date", nullable: true),
                amounts_turned = table.Column<bool>(type: "boolean", nullable: true),
                balance_turned = table.Column<bool>(type: "boolean", nullable: true),
                trouble = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                covered_to = table.Column<DateOnly>(type: "date", nullable: true),
                settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                unread_accepted = table.Column<string[]>(type: "text[]", nullable: false),
                doubted_on = table.Column<DateOnly>(type: "date", nullable: true),
                leap_on = table.Column<DateOnly>(type: "date", nullable: true),
                stop_from = table.Column<DateOnly>(type: "date", nullable: true),
                stop_until = table.Column<DateOnly>(type: "date", nullable: true),
                show_next = table.Column<bool>(type: "boolean", nullable: false),
                fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                moved_on = table.Column<DateOnly>(type: "date", nullable: true),
                balance_cents = table.Column<long>(type: "bigint", nullable: true),
                balance_as_of = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                off_since = table.Column<DateOnly>(type: "date", nullable: true),
                off_count = table.Column<int>(type: "integer", nullable: false),
                same_cents = table.Column<long>(type: "bigint", nullable: true),
                same_since = table.Column<DateOnly>(type: "date", nullable: true),
                same_count = table.Column<int>(type: "integer", nullable: false),
                agreed_to = table.Column<DateOnly>(type: "date", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feed_accounts", x => x.id);
                table.ForeignKey(
                    name: "FK_feed_accounts_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_feed_accounts_feed_banks_bank_id",
                    column: x => x.bank_id,
                    principalTable: "feed_banks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_imports_feed_account_id",
            table: "imports",
            column: "feed_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_feed_accounts_account_id",
            table: "feed_accounts",
            column: "account_id",
            unique: true,
            filter: "account_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_feed_accounts_bank_id_ref_print",
            table: "feed_accounts",
            columns: new[] { "bank_id", "ref_print" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_feed_banks_connection_id_ref_print",
            table: "feed_banks",
            columns: new[] { "connection_id", "ref_print" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_feed_connections_added_by",
            table: "feed_connections",
            column: "added_by");

        migrationBuilder.CreateIndex(
            name: "IX_feed_ids_import_id",
            table: "feed_ids",
            column: "import_id");

        migrationBuilder.CreateIndex(
            name: "IX_feed_ids_transaction_id",
            table: "feed_ids",
            column: "transaction_id");

        migrationBuilder.AddForeignKey(
            name: "FK_imports_feed_accounts_feed_account_id",
            table: "imports",
            column: "feed_account_id",
            principalTable: "feed_accounts",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_imports_feed_accounts_feed_account_id",
            table: "imports");

        migrationBuilder.DropTable(
            name: "feed_accounts");

        migrationBuilder.DropTable(
            name: "feed_ids");

        migrationBuilder.DropTable(
            name: "feed_left_out");

        migrationBuilder.DropTable(
            name: "feed_paces");

        migrationBuilder.DropTable(
            name: "feed_turns");

        migrationBuilder.DropTable(
            name: "feed_banks");

        migrationBuilder.DropTable(
            name: "feed_connections");

        migrationBuilder.DropIndex(
            name: "IX_imports_feed_account_id",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "feed_account_id",
            table: "imports");
    }
}
