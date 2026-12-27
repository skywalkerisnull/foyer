using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225220052_AddEnvelopeGoals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<Guid>(
            name: "account_id",
            table: "goals",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<Guid>(
            name: "envelope_id",
            table: "goals",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_goals_envelope_id",
            table: "goals",
            column: "envelope_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_goals_place",
            table: "goals",
            sql: "num_nonnulls(account_id, envelope_id) = 1");

        migrationBuilder.AddForeignKey(
            name: "FK_goals_envelopes_envelope_id",
            table: "goals",
            column: "envelope_id",
            principalTable: "envelopes",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_goals_envelopes_envelope_id",
            table: "goals");

        migrationBuilder.DropIndex(
            name: "IX_goals_envelope_id",
            table: "goals");

        migrationBuilder.DropCheckConstraint(
            name: "ck_goals_place",
            table: "goals");

        migrationBuilder.DropColumn(
            name: "envelope_id",
            table: "goals");

        migrationBuilder.AlterColumn<Guid>(
            name: "account_id",
            table: "goals",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);
    }
}
