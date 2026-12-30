using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy doesn't say what the banks' files gave, as no import from before this does, and then none counts as proof; nor that an account is paid no interest, which nobody could say then")]
public partial class _20261229232526_ImportsKeepTheBanksBalance : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "bank_balance_cents",
            table: "imports",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "bank_balance_on",
            table: "imports",
            type: "date",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_imports_bank_balance_whole",
            table: "imports",
            sql: "num_nulls(bank_balance_cents, bank_balance_on) IN (0, 2)");

        migrationBuilder.AddColumn<bool>(
            name: "no_interest",
            table: "accounts",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "no_interest",
            table: "accounts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_imports_bank_balance_whole",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "bank_balance_cents",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "bank_balance_on",
            table: "imports");
    }
}
