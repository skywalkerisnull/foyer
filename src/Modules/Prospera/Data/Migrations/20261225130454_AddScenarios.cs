using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225130454_AddScenarios : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "scenarios",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_scenarios", x => x.id);
                table.ForeignKey(
                    name: "FK_scenarios_people_created_by",
                    column: x => x.created_by,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "scenario_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                scenario_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: true),
                subject_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                from_date = table.Column<DateOnly>(type: "date", nullable: true),
                to_date = table.Column<DateOnly>(type: "date", nullable: true),
                rate_bp = table.Column<int>(type: "integer", nullable: true),
                delta_bp = table.Column<int>(type: "integer", nullable: true),
                rate_scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                amount_cents = table.Column<long>(type: "bigint", nullable: true),
                percent_bp = table.Column<int>(type: "integer", nullable: true),
                frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                repayment_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                interest_only_until = table.Column<DateOnly>(type: "date", nullable: true),
                term_ends = table.Column<DateOnly>(type: "date", nullable: true),
                costs_cents = table.Column<long>(type: "bigint", nullable: true),
                from_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                to_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                paid_from_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                flow_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                indexation = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                own_rate_bp = table.Column<int>(type: "integer", nullable: true),
                taxable = table.Column<bool>(type: "boolean", nullable: true),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                gross_yearly_cents = table.Column<long>(type: "bigint", nullable: true),
                net_per_pay_cents = table.Column<long>(type: "bigint", nullable: true),
                sacrifice_per_pay_cents = table.Column<long>(type: "bigint", nullable: true),
                super_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                price_cents = table.Column<long>(type: "bigint", nullable: true),
                deposit_cents = table.Column<long>(type: "bigint", nullable: true),
                months = table.Column<int>(type: "integer", nullable: true),
                years = table.Column<int>(type: "integer", nullable: true),
                interest_only_years = table.Column<int>(type: "integer", nullable: true),
                growth_bp = table.Column<int>(type: "integer", nullable: true),
                yearly_costs_cents = table.Column<long>(type: "bigint", nullable: true),
                investment = table.Column<bool>(type: "boolean", nullable: true),
                weekly_rent_cents = table.Column<long>(type: "bigint", nullable: true),
                capital_works_yearly_cents = table.Column<long>(type: "bigint", nullable: true),
                new_build = table.Column<bool>(type: "boolean", nullable: true),
                assumption = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                value_bp = table.Column<int>(type: "integer", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_scenario_changes", x => x.id);
                table.CheckConstraint("ck_scenario_changes_amount", "kind NOT IN ('SetRepayment', 'OneOff', 'AddFlow') OR num_nulls(amount_cents) = 0");
                table.CheckConstraint("ck_scenario_changes_assumption", "kind NOT IN ('SetAssumption') OR num_nulls(assumption, value_bp) = 0");
                table.CheckConstraint("ck_scenario_changes_bought", "kind NOT IN ('BuyCar', 'BuyProperty') OR num_nulls(price_cents, deposit_cents, growth_bp) = 0");
                table.CheckConstraint("ck_scenario_changes_car", "kind NOT IN ('BuyCar') OR num_nulls(months, frequency) = 0");
                table.CheckConstraint("ck_scenario_changes_flow", "kind NOT IN ('AddFlow') OR num_nulls(flow_kind, frequency, indexation, taxable) = 0");
                table.CheckConstraint("ck_scenario_changes_from", "kind NOT IN ('SetRate', 'ShiftRates', 'SetRepayment', 'SetRepaymentType', 'Refinance', 'OneOff', 'AddFlow', 'ChangeFlow', 'EndFlow', 'ChangeSpending', 'ChangePay', 'AddPay', 'BuyCar', 'BuyProperty') OR num_nulls(from_date) = 0");
                table.CheckConstraint("ck_scenario_changes_named", "kind NOT IN ('OneOff', 'AddFlow', 'AddPay', 'BuyCar', 'BuyProperty') OR num_nulls(name) = 0");
                table.CheckConstraint("ck_scenario_changes_new_amount", "kind NOT IN ('ChangeFlow', 'ChangeSpending') OR num_nonnulls(amount_cents, percent_bp) = 1");
                table.CheckConstraint("ck_scenario_changes_new_pay", "kind <> 'ChangePay' OR num_nonnulls(gross_yearly_cents, percent_bp) > 0");
                table.CheckConstraint("ck_scenario_changes_pay", "kind NOT IN ('AddPay') OR num_nulls(person_id, to_account_id, gross_yearly_cents, sacrifice_per_pay_cents, frequency) = 0");
                table.CheckConstraint("ck_scenario_changes_property", "kind NOT IN ('BuyProperty') OR num_nulls(years, interest_only_years, costs_cents, yearly_costs_cents, investment, weekly_rent_cents, capital_works_yearly_cents, new_build) = 0");
                table.CheckConstraint("ck_scenario_changes_rate", "kind NOT IN ('SetRate', 'Refinance', 'BuyCar', 'BuyProperty') OR num_nulls(rate_bp) = 0");
                table.CheckConstraint("ck_scenario_changes_refinance", "kind NOT IN ('Refinance') OR num_nulls(term_ends, costs_cents) = 0");
                table.CheckConstraint("ck_scenario_changes_repayment_type", "kind NOT IN ('SetRepaymentType', 'BuyProperty') OR num_nulls(repayment_type) = 0");
                table.CheckConstraint("ck_scenario_changes_shift", "kind NOT IN ('ShiftRates') OR num_nulls(delta_bp, rate_scope) = 0");
                table.CheckConstraint("ck_scenario_changes_subject", "kind NOT IN ('SetRate', 'SetRepayment', 'SetRepaymentType', 'Refinance', 'ChangeFlow', 'EndFlow', 'ChangePay') OR num_nulls(subject_id) = 0");
                table.ForeignKey(
                    name: "FK_scenario_changes_scenarios_scenario_id",
                    column: x => x.scenario_id,
                    principalTable: "scenarios",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "scenario_change_owners",
            columns: table => new
            {
                change_id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                basis_points = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_scenario_change_owners", x => new { x.change_id, x.person_id });
                table.CheckConstraint("ck_scenario_change_owners_share", "basis_points BETWEEN 1 AND 10000");
                table.ForeignKey(
                    name: "FK_scenario_change_owners_scenario_changes_change_id",
                    column: x => x.change_id,
                    principalTable: "scenario_changes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_scenario_changes_scenario_id_position",
            table: "scenario_changes",
            columns: new[] { "scenario_id", "position" });

        migrationBuilder.CreateIndex(
            name: "IX_scenarios_created_by",
            table: "scenarios",
            column: "created_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "scenario_change_owners");

        migrationBuilder.DropTable(
            name: "scenario_changes");

        migrationBuilder.DropTable(
            name: "scenarios");
    }
}
