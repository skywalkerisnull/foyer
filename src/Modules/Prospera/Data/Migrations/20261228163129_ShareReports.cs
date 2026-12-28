using Prospera.Server.StartAgain;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy has no reports, and an entry, price or security without one is one that was typed")]
public partial class _20261228163129_ShareReports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "share_report_id",
            table: "security_prices",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "share_report_id",
            table: "securities",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "share_report_id",
            table: "holding_entries",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "movement_words",
            columns: table => new
            {
                word = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                meaning = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_movement_words", x => x.word);
            });

        migrationBuilder.CreateTable(
            name: "share_reports",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                as_at = table.Column<DateOnly>(type: "date", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: true),
                entry_count = table.Column<int>(type: "integer", nullable: false),
                price_count = table.Column<int>(type: "integer", nullable: false),
                security_count = table.Column<int>(type: "integer", nullable: false),
                removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                removed_by = table.Column<Guid>(type: "uuid", nullable: true),
                kept_count = table.Column<int>(type: "integer", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_share_reports", x => x.id);
                table.CheckConstraint("ck_share_reports_kept_ones_have_an_account", "account_id IS NOT NULL OR state IN ('Draft', 'Discarded')");
                table.CheckConstraint("ck_share_reports_only_drafts_have_content", "(state = 'Draft') = (content IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_share_reports_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "share_report_numbers",
            columns: table => new
            {
                share_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                number_print = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                key_id = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_share_report_numbers", x => new { x.share_report_id, x.number_print });
                table.ForeignKey(
                    name: "FK_share_report_numbers_share_reports_share_report_id",
                    column: x => x.share_report_id,
                    principalTable: "share_reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "share_report_recognised",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                share_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                security_id = table.Column<Guid>(type: "uuid", nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                price_date = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_share_report_recognised", x => x.id);
                table.CheckConstraint("ck_share_report_recognised_one_thing", "entry_id IS NULL OR price_date IS NULL");
                table.ForeignKey(
                    name: "FK_share_report_recognised_holding_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "holding_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_share_report_recognised_securities_security_id",
                    column: x => x.security_id,
                    principalTable: "securities",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_share_report_recognised_share_reports_share_report_id",
                    column: x => x.share_report_id,
                    principalTable: "share_reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_security_prices_share_report_id",
            table: "security_prices",
            column: "share_report_id",
            filter: "share_report_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_securities_share_report_id",
            table: "securities",
            column: "share_report_id",
            filter: "share_report_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_holding_entries_share_report_id",
            table: "holding_entries",
            column: "share_report_id",
            filter: "share_report_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_share_report_recognised_entry_id",
            table: "share_report_recognised",
            column: "entry_id");

        migrationBuilder.CreateIndex(
            name: "IX_share_report_recognised_security_id",
            table: "share_report_recognised",
            column: "security_id");

        migrationBuilder.CreateIndex(
            name: "IX_share_report_recognised_share_report_id",
            table: "share_report_recognised",
            column: "share_report_id");

        migrationBuilder.CreateIndex(
            name: "IX_share_reports_account_id",
            table: "share_reports",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_share_reports_created_at",
            table: "share_reports",
            column: "created_at",
            filter: "state = 'Draft'");

        migrationBuilder.AddForeignKey(
            name: "FK_holding_entries_share_reports_share_report_id",
            table: "holding_entries",
            column: "share_report_id",
            principalTable: "share_reports",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_securities_share_reports_share_report_id",
            table: "securities",
            column: "share_report_id",
            principalTable: "share_reports",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_security_prices_share_reports_share_report_id",
            table: "security_prices",
            column: "share_report_id",
            principalTable: "share_reports",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_holding_entries_share_reports_share_report_id",
            table: "holding_entries");

        migrationBuilder.DropForeignKey(
            name: "FK_securities_share_reports_share_report_id",
            table: "securities");

        migrationBuilder.DropForeignKey(
            name: "FK_security_prices_share_reports_share_report_id",
            table: "security_prices");

        migrationBuilder.DropTable(
            name: "movement_words");

        migrationBuilder.DropTable(
            name: "share_report_numbers");

        migrationBuilder.DropTable(
            name: "share_report_recognised");

        migrationBuilder.DropTable(
            name: "share_reports");

        migrationBuilder.DropIndex(
            name: "IX_security_prices_share_report_id",
            table: "security_prices");

        migrationBuilder.DropIndex(
            name: "IX_securities_share_report_id",
            table: "securities");

        migrationBuilder.DropIndex(
            name: "IX_holding_entries_share_report_id",
            table: "holding_entries");

        migrationBuilder.DropColumn(
            name: "share_report_id",
            table: "security_prices");

        migrationBuilder.DropColumn(
            name: "share_report_id",
            table: "securities");

        migrationBuilder.DropColumn(
            name: "share_report_id",
            table: "holding_entries");
    }
}
