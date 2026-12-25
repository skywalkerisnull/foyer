using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225123117_LetEnvelopesTakeOver : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_envelope_categories",
            table: "envelope_categories");

        migrationBuilder.DropIndex(
            name: "IX_envelope_categories_envelope_id",
            table: "envelope_categories");

        migrationBuilder.DropPrimaryKey(
            name: "PK_envelope_accounts",
            table: "envelope_accounts");

        migrationBuilder.DropIndex(
            name: "IX_envelope_accounts_envelope_id",
            table: "envelope_accounts");

        migrationBuilder.DropColumn(
            name: "budget_id",
            table: "envelope_categories");

        migrationBuilder.DropColumn(
            name: "budget_id",
            table: "envelope_accounts");

        migrationBuilder.AddPrimaryKey(
            name: "PK_envelope_categories",
            table: "envelope_categories",
            columns: new[] { "envelope_id", "category_id" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_envelope_accounts",
            table: "envelope_accounts",
            columns: new[] { "envelope_id", "account_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_envelope_categories",
            table: "envelope_categories");

        migrationBuilder.DropPrimaryKey(
            name: "PK_envelope_accounts",
            table: "envelope_accounts");

        migrationBuilder.AddColumn<Guid>(
            name: "budget_id",
            table: "envelope_categories",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        migrationBuilder.AddColumn<Guid>(
            name: "budget_id",
            table: "envelope_accounts",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        migrationBuilder.AddPrimaryKey(
            name: "PK_envelope_categories",
            table: "envelope_categories",
            columns: new[] { "budget_id", "category_id" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_envelope_accounts",
            table: "envelope_accounts",
            columns: new[] { "budget_id", "account_id" });

        migrationBuilder.CreateIndex(
            name: "IX_envelope_categories_envelope_id",
            table: "envelope_categories",
            column: "envelope_id");

        migrationBuilder.CreateIndex(
            name: "IX_envelope_accounts_envelope_id",
            table: "envelope_accounts",
            column: "envelope_id");
    }
}
