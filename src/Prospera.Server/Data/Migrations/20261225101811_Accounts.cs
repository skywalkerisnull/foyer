using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225101811_Accounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "accounts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                institution = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                last_four = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                opening_date = table.Column<DateOnly>(type: "date", nullable: false),
                opening_balance_cents = table.Column<long>(type: "bigint", nullable: false),
                closed_on = table.Column<DateOnly>(type: "date", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_accounts", x => x.id);
                table.CheckConstraint("ck_accounts_closed_after_opening", "closed_on IS NULL OR source = 'Values' OR closed_on >= opening_date");
                table.CheckConstraint("ck_accounts_values_have_no_opening", "source <> 'Values' OR opening_balance_cents = 0");
            });

        migrationBuilder.CreateTable(
            name: "changes",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                person_name = table.Column<string>(type: "text", nullable: false),
                record_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                record_id = table.Column<Guid>(type: "uuid", nullable: false),
                action = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_changes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "account_shares",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                basis_points = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_shares", x => new { x.account_id, x.person_id });
                table.CheckConstraint("ck_account_shares_basis_points", "basis_points BETWEEN 1 AND 10000");
                table.ForeignKey(
                    name: "FK_account_shares_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_account_shares_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "recorded_values",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recorded_values", x => new { x.account_id, x.date });
                table.ForeignKey(
                    name: "FK_recorded_values_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "changed_fields",
            columns: table => new
            {
                change_id = table.Column<long>(type: "bigint", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                field = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                old = table.Column<string>(type: "text", nullable: true),
                @new = table.Column<string>(name: "new", type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_changed_fields", x => new { x.change_id, x.position });
                table.ForeignKey(
                    name: "FK_changed_fields_changes_change_id",
                    column: x => x.change_id,
                    principalTable: "changes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_account_shares_person_id",
            table: "account_shares",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_changes_record_id_id",
            table: "changes",
            columns: new[] { "record_id", "id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_shares");

        migrationBuilder.DropTable(
            name: "changed_fields");

        migrationBuilder.DropTable(
            name: "recorded_values");

        migrationBuilder.DropTable(
            name: "changes");

        migrationBuilder.DropTable(
            name: "accounts");
    }
}
