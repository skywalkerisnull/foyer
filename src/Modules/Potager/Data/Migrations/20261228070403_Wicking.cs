using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228070403_Wicking : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "has_float",
            schema: "potager",
            table: "beds",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<short>(
            name: "reservoir_litres",
            schema: "potager",
            table: "beds",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "water_factor",
            schema: "potager",
            table: "beds",
            type: "numeric(4,2)",
            precision: 4,
            scale: 2,
            nullable: false,
            defaultValue: 1.20m);

        migrationBuilder.CreateTable(
            name: "fills",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: false),
                filled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                found = table.Column<short>(type: "smallint", nullable: false),
                only_looked = table.Column<bool>(type: "boolean", nullable: false),
                factor_before = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                factor_after = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                expected_left = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: true),
                filled_by = table.Column<Guid>(type: "uuid", nullable: true),
                low_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                empty_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_fills", x => x.id);
                table.CheckConstraint("ck_fills_expected", "expected_left BETWEEN 0 AND 1");
                table.CheckConstraint("ck_fills_factor", "factor_before BETWEEN 0.5 AND 2.5 AND factor_after BETWEEN 0.5 AND 2.5");
                table.CheckConstraint("ck_fills_found", "found BETWEEN 0 AND 6 AND (found > 0 OR NOT only_looked)");
                table.ForeignKey(
                    name: "FK_fills_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_fills_people_filled_by",
                    column: x => x.filled_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "fill_notices",
            schema: "potager",
            columns: table => new
            {
                fill_id = table.Column<Guid>(type: "uuid", nullable: false),
                subject = table.Column<string>(type: "text", nullable: false),
                empty = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_fill_notices", x => new { x.fill_id, x.subject, x.empty });
                table.ForeignKey(
                    name: "FK_fill_notices_fills_fill_id",
                    column: x => x.fill_id,
                    principalSchema: "potager",
                    principalTable: "fills",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_float",
            schema: "potager",
            table: "beds",
            sql: "reservoir_litres IS NOT NULL OR NOT has_float");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_reservoir",
            schema: "potager",
            table: "beds",
            sql: "reservoir_litres BETWEEN 5 AND 2000 AND water_factor BETWEEN 0.5 AND 2.5");

        migrationBuilder.CreateIndex(
            name: "IX_fills_bed_id_filled_at",
            schema: "potager",
            table: "fills",
            columns: new[] { "bed_id", "filled_at" });

        migrationBuilder.CreateIndex(
            name: "IX_fills_filled_by",
            schema: "potager",
            table: "fills",
            column: "filled_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "fill_notices",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "fills",
            schema: "potager");

        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_float",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_reservoir",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "has_float",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "reservoir_litres",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "water_factor",
            schema: "potager",
            table: "beds");
    }
}
