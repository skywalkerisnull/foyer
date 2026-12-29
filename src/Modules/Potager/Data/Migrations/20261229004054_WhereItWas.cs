using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261229004054_WhereItWas : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "asked_days",
            schema: "potager",
            table: "sprays",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "tree_id",
            schema: "potager",
            table: "harvests",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "planting_moves",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_id = table.Column<Guid>(type: "uuid", nullable: false),
                from_bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                to_bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                moved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_planting_moves", x => x.id);
                table.ForeignKey(
                    name: "FK_planting_moves_beds_from_bed_id",
                    column: x => x.from_bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_planting_moves_beds_to_bed_id",
                    column: x => x.to_bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_planting_moves_plantings_planting_id",
                    column: x => x.planting_id,
                    principalSchema: "potager",
                    principalTable: "plantings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_sprays_asked",
            schema: "potager",
            table: "sprays",
            sql: "asked_days IS NULL OR (asked_days BETWEEN 0 AND 365 AND withholding_days IS NOT NULL)");

        migrationBuilder.CreateIndex(
            name: "IX_harvests_tree_id",
            schema: "potager",
            table: "harvests",
            column: "tree_id");

        migrationBuilder.CreateIndex(
            name: "IX_planting_moves_from_bed_id",
            schema: "potager",
            table: "planting_moves",
            column: "from_bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_planting_moves_planting_id",
            schema: "potager",
            table: "planting_moves",
            column: "planting_id");

        migrationBuilder.CreateIndex(
            name: "IX_planting_moves_to_bed_id",
            schema: "potager",
            table: "planting_moves",
            column: "to_bed_id");

        migrationBuilder.AddForeignKey(
            name: "FK_harvests_beds_tree_id",
            schema: "potager",
            table: "harvests",
            column: "tree_id",
            principalSchema: "potager",
            principalTable: "beds",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_harvests_beds_tree_id",
            schema: "potager",
            table: "harvests");

        migrationBuilder.DropTable(
            name: "planting_moves",
            schema: "potager");

        migrationBuilder.DropCheckConstraint(
            name: "ck_sprays_asked",
            schema: "potager",
            table: "sprays");

        migrationBuilder.DropIndex(
            name: "IX_harvests_tree_id",
            schema: "potager",
            table: "harvests");

        migrationBuilder.DropColumn(
            name: "asked_days",
            schema: "potager",
            table: "sprays");

        migrationBuilder.DropColumn(
            name: "tree_id",
            schema: "potager",
            table: "harvests");
    }
}
