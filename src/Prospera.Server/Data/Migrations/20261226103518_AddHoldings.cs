using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226103518_AddHoldings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "securities",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                exchange = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                no_longer_trades_from = table.Column<DateOnly>(type: "date", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_securities", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "holding_entries",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                security_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                settles_on = table.Column<DateOnly>(type: "date", nullable: true),
                units_e8 = table.Column<long>(type: "bigint", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                brokerage_cents = table.Column<long>(type: "bigint", nullable: false),
                cost_basis = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                franking_credit_cents = table.Column<long>(type: "bigint", nullable: true),
                franked_cents = table.Column<long>(type: "bigint", nullable: true),
                unfranked_cents = table.Column<long>(type: "bigint", nullable: true),
                withheld_cents = table.Column<long>(type: "bigint", nullable: true),
                carried_forward_cents = table.Column<long>(type: "bigint", nullable: true),
                other_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                reference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_holding_entries", x => x.id);
                table.CheckConstraint("ck_holding_entries_amounts", "amount_cents >= 0 AND brokerage_cents >= 0 AND (units_e8 >= 0 OR kind = 'Correction')");
                table.CheckConstraint("ck_holding_entries_other_account", "other_account_id IS NULL OR (kind = 'TransferOut' AND other_account_id <> account_id)");
                table.ForeignKey(
                    name: "FK_holding_entries_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_holding_entries_accounts_other_account_id",
                    column: x => x.other_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_holding_entries_securities_security_id",
                    column: x => x.security_id,
                    principalTable: "securities",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "security_past_codes",
            columns: table => new
            {
                security_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                until = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_security_past_codes", x => new { x.security_id, x.code });
                table.ForeignKey(
                    name: "FK_security_past_codes_securities_security_id",
                    column: x => x.security_id,
                    principalTable: "securities",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "security_prices",
            columns: table => new
            {
                security_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                price_micros = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_security_prices", x => new { x.security_id, x.date, x.source });
                table.CheckConstraint("ck_security_prices_not_negative", "price_micros >= 0");
                table.ForeignKey(
                    name: "FK_security_prices_securities_security_id",
                    column: x => x.security_id,
                    principalTable: "securities",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "security_splits",
            columns: table => new
            {
                security_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                new_units = table.Column<int>(type: "integer", nullable: false),
                old_units = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_security_splits", x => new { x.security_id, x.date });
                table.CheckConstraint("ck_security_splits_ratio", "new_units > 0 AND old_units > 0 AND new_units <> old_units");
                table.ForeignKey(
                    name: "FK_security_splits_securities_security_id",
                    column: x => x.security_id,
                    principalTable: "securities",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_holding_entries_account_id_security_id_date",
            table: "holding_entries",
            columns: new[] { "account_id", "security_id", "date" });

        migrationBuilder.CreateIndex(
            name: "IX_holding_entries_other_account_id",
            table: "holding_entries",
            column: "other_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_holding_entries_security_id",
            table: "holding_entries",
            column: "security_id");

        migrationBuilder.CreateIndex(
            name: "IX_securities_exchange_code",
            table: "securities",
            columns: new[] { "exchange", "code" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "holding_entries");

        migrationBuilder.DropTable(
            name: "security_past_codes");

        migrationBuilder.DropTable(
            name: "security_prices");

        migrationBuilder.DropTable(
            name: "security_splits");

        migrationBuilder.DropTable(
            name: "securities");
    }
}
