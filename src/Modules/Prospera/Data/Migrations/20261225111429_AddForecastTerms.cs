using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225111429_AddForecastTerms : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account_terms",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                paid_from_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                repayment_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                interest_only_until = table.Column<DateOnly>(type: "date", nullable: true),
                term_ends = table.Column<DateOnly>(type: "date", nullable: true),
                repayment_frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                first_repayment = table.Column<DateOnly>(type: "date", nullable: true),
                set_repayment_cents = table.Column<long>(type: "bigint", nullable: true),
                charge_day = table.Column<int>(type: "integer", nullable: true),
                fixed_until = table.Column<DateOnly>(type: "date", nullable: true),
                bonus_bp = table.Column<int>(type: "integer", nullable: true),
                bonus_rule = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                card_rate_bp = table.Column<int>(type: "integer", nullable: true),
                statement_day = table.Column<int>(type: "integer", nullable: true),
                due_day = table.Column<int>(type: "integer", nullable: true),
                paid_in_full = table.Column<bool>(type: "boolean", nullable: true),
                set_payment_cents = table.Column<long>(type: "bigint", nullable: true),
                yearly_rate_bp = table.Column<int>(type: "integer", nullable: true),
                income_yield_bp = table.Column<int>(type: "integer", nullable: true),
                income_paid_to_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_terms", x => x.account_id);
                table.CheckConstraint("ck_account_terms_card", "kind <> 'Card' OR num_nulls(paid_from_account_id, card_rate_bp, statement_day, due_day, paid_in_full, set_payment_cents) = 0");
                table.CheckConstraint("ck_account_terms_growth", "kind <> 'Growth' OR num_nulls(yearly_rate_bp, income_yield_bp) = 0");
                table.CheckConstraint("ck_account_terms_loan", "kind <> 'Loan' OR num_nulls(paid_from_account_id, repayment_type, term_ends, repayment_frequency, first_repayment, set_repayment_cents, charge_day) = 0");
                table.CheckConstraint("ck_account_terms_savings", "kind <> 'Savings' OR num_nulls(bonus_bp, bonus_rule) = 0");
                table.ForeignKey(
                    name: "FK_account_terms_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_account_terms_accounts_income_paid_to_account_id",
                    column: x => x.income_paid_to_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_account_terms_accounts_paid_from_account_id",
                    column: x => x.paid_from_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "assumptions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                years = table.Column<int>(type: "integer", nullable: false),
                inflation_bp = table.Column<int>(type: "integer", nullable: false),
                wage_growth_bp = table.Column<int>(type: "integer", nullable: false),
                property_growth_bp = table.Column<int>(type: "integer", nullable: false),
                shares_growth_bp = table.Column<int>(type: "integer", nullable: false),
                super_growth_bp = table.Column<int>(type: "integer", nullable: false),
                vehicle_growth_bp = table.Column<int>(type: "integer", nullable: false),
                settlement_month = table.Column<int>(type: "integer", nullable: false),
                settlement_day = table.Column<int>(type: "integer", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_assumptions", x => x.id);
                table.CheckConstraint("ck_assumptions_one_row", "id = '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'");
            });

        migrationBuilder.CreateTable(
            name: "pay_details",
            columns: table => new
            {
                recurring_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                gross_yearly_cents = table.Column<long>(type: "bigint", nullable: false),
                net_per_pay_cents = table.Column<long>(type: "bigint", nullable: true),
                sacrifice_per_pay_cents = table.Column<long>(type: "bigint", nullable: false),
                super_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pay_details", x => x.recurring_item_id);
                table.CheckConstraint("ck_pay_details_amounts", "gross_yearly_cents > 0 AND net_per_pay_cents >= 0 AND sacrifice_per_pay_cents >= 0");
                table.ForeignKey(
                    name: "FK_pay_details_accounts_super_account_id",
                    column: x => x.super_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "person_tax",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                other_deductions_yearly_cents = table.Column<long>(type: "bigint", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_person_tax", x => x.person_id);
                table.CheckConstraint("ck_person_tax_deductions", "other_deductions_yearly_cents >= 0");
                table.ForeignKey(
                    name: "FK_person_tax_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "rental_details",
            columns: table => new
            {
                property_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                loan_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                capital_works_yearly_cents = table.Column<long>(type: "bigint", nullable: false),
                losses_reduce_other_income = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rental_details", x => x.property_account_id);
                table.CheckConstraint("ck_rental_details_capital_works", "capital_works_yearly_cents >= 0");
                table.ForeignKey(
                    name: "FK_rental_details_accounts_loan_account_id",
                    column: x => x.loan_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_rental_details_accounts_property_account_id",
                    column: x => x.property_account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "account_offsets",
            columns: table => new
            {
                loan_id = table.Column<Guid>(type: "uuid", nullable: false),
                offset_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_offsets", x => new { x.loan_id, x.offset_id });
                table.ForeignKey(
                    name: "FK_account_offsets_account_terms_loan_id",
                    column: x => x.loan_id,
                    principalTable: "account_terms",
                    principalColumn: "account_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_account_offsets_accounts_offset_id",
                    column: x => x.offset_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "account_rate_steps",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                from_date = table.Column<DateOnly>(type: "date", nullable: false),
                rate_bp = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_rate_steps", x => new { x.account_id, x.from_date });
                table.CheckConstraint("ck_account_rate_steps_rate", "rate_bp BETWEEN 0 AND 5000");
                table.ForeignKey(
                    name: "FK_account_rate_steps_account_terms_account_id",
                    column: x => x.account_id,
                    principalTable: "account_terms",
                    principalColumn: "account_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "rental_flows",
            columns: table => new
            {
                recurring_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                property_account_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rental_flows", x => x.recurring_item_id);
                table.ForeignKey(
                    name: "FK_rental_flows_rental_details_property_account_id",
                    column: x => x.property_account_id,
                    principalTable: "rental_details",
                    principalColumn: "property_account_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_account_offsets_offset_id",
            table: "account_offsets",
            column: "offset_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_account_terms_income_paid_to_account_id",
            table: "account_terms",
            column: "income_paid_to_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_account_terms_paid_from_account_id",
            table: "account_terms",
            column: "paid_from_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_pay_details_super_account_id",
            table: "pay_details",
            column: "super_account_id");

        migrationBuilder.CreateIndex(
            name: "IX_rental_details_loan_account_id",
            table: "rental_details",
            column: "loan_account_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_rental_flows_property_account_id",
            table: "rental_flows",
            column: "property_account_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_offsets");

        migrationBuilder.DropTable(
            name: "account_rate_steps");

        migrationBuilder.DropTable(
            name: "assumptions");

        migrationBuilder.DropTable(
            name: "pay_details");

        migrationBuilder.DropTable(
            name: "person_tax");

        migrationBuilder.DropTable(
            name: "rental_flows");

        migrationBuilder.DropTable(
            name: "account_terms");

        migrationBuilder.DropTable(
            name: "rental_details");
    }
}
