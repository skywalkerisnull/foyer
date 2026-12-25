using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225115645_AddBudgets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "budget_accounts",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                in_budget = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_budget_accounts", x => x.account_id);
                table.ForeignKey(
                    name: "FK_budget_accounts_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "budgets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                start_week = table.Column<DateOnly>(type: "date", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_budgets", x => x.id);
                table.CheckConstraint("ck_budgets_id_says_whose", "id = COALESCE(person_id, 'b0d6e7a0-5a0e-4c3e-9f5b-6a6f696e7400')");
                table.CheckConstraint("ck_budgets_start_week", "EXTRACT(ISODOW FROM start_week) = 1");
                table.ForeignKey(
                    name: "FK_budgets_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "envelopes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                opening_cents = table.Column<long>(type: "bigint", nullable: false),
                start_week = table.Column<DateOnly>(type: "date", nullable: false),
                archived_from = table.Column<DateOnly>(type: "date", nullable: true),
                position = table.Column<int>(type: "integer", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_envelopes", x => x.id);
                table.CheckConstraint("ck_envelopes_archived_from", "EXTRACT(ISODOW FROM archived_from) = 1 AND archived_from >= start_week");
                table.CheckConstraint("ck_envelopes_start_week", "EXTRACT(ISODOW FROM start_week) = 1");
                table.ForeignKey(
                    name: "FK_envelopes_budgets_budget_id",
                    column: x => x.budget_id,
                    principalTable: "budgets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "envelope_accounts",
            columns: table => new
            {
                budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                envelope_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_envelope_accounts", x => new { x.budget_id, x.account_id });
                table.ForeignKey(
                    name: "FK_envelope_accounts_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_envelope_accounts_envelopes_envelope_id",
                    column: x => x.envelope_id,
                    principalTable: "envelopes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "envelope_amounts",
            columns: table => new
            {
                envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                from_week = table.Column<DateOnly>(type: "date", nullable: false),
                weekly_cents = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_envelope_amounts", x => new { x.envelope_id, x.from_week });
                table.CheckConstraint("ck_envelope_amounts_week", "EXTRACT(ISODOW FROM from_week) = 1 AND weekly_cents >= 0");
                table.ForeignKey(
                    name: "FK_envelope_amounts_envelopes_envelope_id",
                    column: x => x.envelope_id,
                    principalTable: "envelopes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "envelope_categories",
            columns: table => new
            {
                budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                envelope_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_envelope_categories", x => new { x.budget_id, x.category_id });
                table.ForeignKey(
                    name: "FK_envelope_categories_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_envelope_categories_envelopes_envelope_id",
                    column: x => x.envelope_id,
                    principalTable: "envelopes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "envelope_moves",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                from_envelope_id = table.Column<Guid>(type: "uuid", nullable: true),
                to_envelope_id = table.Column<Guid>(type: "uuid", nullable: true),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_envelope_moves", x => x.id);
                table.CheckConstraint("ck_envelope_moves_amount", "amount_cents > 0");
                table.CheckConstraint("ck_envelope_moves_two_ends", "COALESCE(from_envelope_id, to_envelope_id) IS NOT NULL AND from_envelope_id IS DISTINCT FROM to_envelope_id");
                table.ForeignKey(
                    name: "FK_envelope_moves_budgets_budget_id",
                    column: x => x.budget_id,
                    principalTable: "budgets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_envelope_moves_envelopes_from_envelope_id",
                    column: x => x.from_envelope_id,
                    principalTable: "envelopes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_envelope_moves_envelopes_to_envelope_id",
                    column: x => x.to_envelope_id,
                    principalTable: "envelopes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_budgets_person_id",
            table: "budgets",
            column: "person_id",
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "IX_envelope_accounts_account_id",
            table: "envelope_accounts",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelope_accounts_envelope_id",
            table: "envelope_accounts",
            column: "envelope_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelope_categories_category_id",
            table: "envelope_categories",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelope_categories_envelope_id",
            table: "envelope_categories",
            column: "envelope_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelope_moves_budget_id_date",
            table: "envelope_moves",
            columns: new[] { "budget_id", "date" });

        migrationBuilder.CreateIndex(
            name: "IX_envelope_moves_from_envelope_id",
            table: "envelope_moves",
            column: "from_envelope_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelope_moves_to_envelope_id",
            table: "envelope_moves",
            column: "to_envelope_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelopes_budget_id",
            table: "envelopes",
            column: "budget_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "budget_accounts");

        migrationBuilder.DropTable(
            name: "envelope_accounts");

        migrationBuilder.DropTable(
            name: "envelope_amounts");

        migrationBuilder.DropTable(
            name: "envelope_categories");

        migrationBuilder.DropTable(
            name: "envelope_moves");

        migrationBuilder.DropTable(
            name: "envelopes");

        migrationBuilder.DropTable(
            name: "budgets");
    }
}
