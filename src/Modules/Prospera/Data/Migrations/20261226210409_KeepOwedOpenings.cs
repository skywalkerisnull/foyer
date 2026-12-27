using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226210409_KeepOwedOpenings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "owed_openings",
            columns: table => new
            {
                from_date = table.Column<DateOnly>(type: "date", nullable: false),
                debtor_budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                creditor_budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                cents = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_owed_openings", x => new { x.from_date, x.debtor_budget_id, x.creditor_budget_id });
                table.ForeignKey(
                    name: "FK_owed_openings_budgets_creditor_budget_id",
                    column: x => x.creditor_budget_id,
                    principalTable: "budgets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_owed_openings_budgets_debtor_budget_id",
                    column: x => x.debtor_budget_id,
                    principalTable: "budgets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_owed_openings_creditor_budget_id",
            table: "owed_openings",
            column: "creditor_budget_id");

        migrationBuilder.CreateIndex(
            name: "IX_owed_openings_debtor_budget_id",
            table: "owed_openings",
            column: "debtor_budget_id");

        // What the household owed each person when it started is on their budgets so far. The columns stay, for the release before this one.
        migrationBuilder.Sql("""
            INSERT INTO owed_openings (from_date, debtor_budget_id, creditor_budget_id, cents)
            SELECT joint.shared_from, joint.id, person.id, person.owed_opening_cents
            FROM budgets joint CROSS JOIN budgets person
            WHERE joint.person_id IS NULL AND joint.shared_from IS NOT NULL AND person.person_id IS NOT NULL
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "owed_openings");
    }
}
