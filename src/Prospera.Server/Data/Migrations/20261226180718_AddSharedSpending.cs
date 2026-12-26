using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226180718_AddSharedSpending : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_transactions_transfer_account_id",
            table: "transactions");

        migrationBuilder.DropCheckConstraint(
            name: "ck_transactions_transfer_has_no_category",
            table: "transactions");

        migrationBuilder.AddColumn<Guid>(
            name: "for_budget_id",
            table: "transactions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "for_chosen_by",
            table: "transactions",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "None");

        migrationBuilder.AddColumn<string>(
            name: "linked_by",
            table: "transactions",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "None");

        migrationBuilder.AddColumn<string>(
            name: "linked_reason",
            table: "transactions",
            type: "character varying(300)",
            maxLength: 300,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<Guid>(
            name: "settled_by",
            table: "transactions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "settled_for",
            table: "transactions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "settling",
            table: "transactions",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "None");

        migrationBuilder.AddColumn<Guid>(
            name: "for_budget_id",
            table: "transaction_splits",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "for_budget_id",
            table: "category_rules",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "for_budget_id",
            table: "categories",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "owed_opening_cents",
            table: "budgets",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<DateOnly>(
            name: "shared_from",
            table: "budgets",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "for_budget_id",
            table: "accounts",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_transactions_settled_by",
            table: "transactions",
            column: "settled_by",
            filter: "settled_by IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_transfer_account_id",
            table: "transactions",
            column: "transfer_account_id",
            filter: "transfer_account_id IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_transactions_transfer_has_no_category",
            table: "transactions",
            sql: "category_id IS NULL OR (transfer_account_id IS NULL AND (transfer_id IS NULL OR amount_cents < 0))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_transactions_settled_by",
            table: "transactions");

        migrationBuilder.DropIndex(
            name: "IX_transactions_transfer_account_id",
            table: "transactions");

        migrationBuilder.DropCheckConstraint(
            name: "ck_transactions_transfer_has_no_category",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "for_budget_id",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "for_chosen_by",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "linked_by",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "linked_reason",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "settled_by",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "settled_for",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "settling",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "for_budget_id",
            table: "transaction_splits");

        migrationBuilder.DropColumn(
            name: "for_budget_id",
            table: "category_rules");

        migrationBuilder.DropColumn(
            name: "for_budget_id",
            table: "categories");

        migrationBuilder.DropColumn(
            name: "owed_opening_cents",
            table: "budgets");

        migrationBuilder.DropColumn(
            name: "shared_from",
            table: "budgets");

        migrationBuilder.DropColumn(
            name: "for_budget_id",
            table: "accounts");

        migrationBuilder.CreateIndex(
            name: "IX_transactions_transfer_account_id",
            table: "transactions",
            column: "transfer_account_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_transactions_transfer_has_no_category",
            table: "transactions",
            sql: "category_id IS NULL OR (transfer_id IS NULL AND transfer_account_id IS NULL)");
    }
}
