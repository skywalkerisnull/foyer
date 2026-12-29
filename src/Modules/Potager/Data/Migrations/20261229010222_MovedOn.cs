using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261229010222_MovedOn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_planting_moves_beds_from_bed_id",
            schema: "potager",
            table: "planting_moves");

        migrationBuilder.DropForeignKey(
            name: "FK_planting_moves_beds_to_bed_id",
            schema: "potager",
            table: "planting_moves");

        migrationBuilder.DropIndex(
            name: "IX_planting_moves_from_bed_id",
            schema: "potager",
            table: "planting_moves");

        migrationBuilder.DropIndex(
            name: "IX_planting_moves_to_bed_id",
            schema: "potager",
            table: "planting_moves");

        migrationBuilder.AddColumn<bool>(
            name: "asked_to_check",
            schema: "potager",
            table: "sprays",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "tree",
            schema: "potager",
            table: "spray_beds",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateOnly>(
            name: "arrived_on",
            schema: "potager",
            table: "planting_moves",
            type: "date",
            nullable: false,
            defaultValue: new DateOnly(1, 1, 1));

        migrationBuilder.AddColumn<DateOnly>(
            name: "left_on",
            schema: "potager",
            table: "planting_moves",
            type: "date",
            nullable: false,
            defaultValue: new DateOnly(1, 1, 1));

        migrationBuilder.Sql("""
            UPDATE potager.planting_moves SET arrived_on = (moved_at AT TIME ZONE 'UTC')::date, left_on = (moved_at AT TIME ZONE 'UTC')::date;
            UPDATE potager.spray_beds s SET tree = true FROM potager.beds b WHERE b.id = s.bed_id AND b.kind = 3;
            """);

        migrationBuilder.AddCheckConstraint(
            name: "ck_sprays_asked_to_check",
            schema: "potager",
            table: "sprays",
            sql: "NOT asked_to_check OR (asked_days IS NULL AND withholding_days IS NOT NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_sprays_asked_to_check",
            schema: "potager",
            table: "sprays");

        migrationBuilder.DropColumn(
            name: "asked_to_check",
            schema: "potager",
            table: "sprays");

        migrationBuilder.DropColumn(
            name: "tree",
            schema: "potager",
            table: "spray_beds");

        migrationBuilder.DropColumn(
            name: "arrived_on",
            schema: "potager",
            table: "planting_moves");

        migrationBuilder.DropColumn(
            name: "left_on",
            schema: "potager",
            table: "planting_moves");

        migrationBuilder.CreateIndex(
            name: "IX_planting_moves_from_bed_id",
            schema: "potager",
            table: "planting_moves",
            column: "from_bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_planting_moves_to_bed_id",
            schema: "potager",
            table: "planting_moves",
            column: "to_bed_id");

        migrationBuilder.AddForeignKey(
            name: "FK_planting_moves_beds_from_bed_id",
            schema: "potager",
            table: "planting_moves",
            column: "from_bed_id",
            principalSchema: "potager",
            principalTable: "beds",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_planting_moves_beds_to_bed_id",
            schema: "potager",
            table: "planting_moves",
            column: "to_bed_id",
            principalSchema: "potager",
            principalTable: "beds",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }
}
