using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228200701_Supports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "climbs",
            schema: "potager",
            table: "plants",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "height_cm",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "before_supports",
            schema: "potager",
            table: "plantings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "support_id",
            schema: "potager",
            table: "plantings",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "supports",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                side = table.Column<short>(type: "smallint", nullable: true),
                area_id = table.Column<Guid>(type: "uuid", nullable: true),
                x1_cm = table.Column<int>(type: "integer", nullable: true),
                y1_cm = table.Column<int>(type: "integer", nullable: true),
                x2_cm = table.Column<int>(type: "integer", nullable: true),
                y2_cm = table.Column<int>(type: "integer", nullable: true),
                height_cm = table.Column<short>(type: "smallint", nullable: false),
                blocks_sun = table.Column<bool>(type: "boolean", nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_supports", x => x.id);
                table.CheckConstraint("ck_supports_height", "height_cm BETWEEN 10 AND 600");
                table.CheckConstraint("ck_supports_kind", "kind BETWEEN 1 AND 5");
                table.CheckConstraint("ck_supports_place", "(bed_id IS NOT NULL AND side BETWEEN 1 AND 5 AND num_nonnulls(area_id, x1_cm, y1_cm, x2_cm, y2_cm) = 0) OR (bed_id IS NULL AND side IS NULL AND num_nulls(area_id, x1_cm, y1_cm, x2_cm, y2_cm) = 0)");
                table.ForeignKey(
                    name: "FK_supports_areas_area_id",
                    column: x => x.area_id,
                    principalSchema: "potager",
                    principalTable: "areas",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_supports_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_plantings_support_id",
            schema: "potager",
            table: "plantings",
            column: "support_id");

        migrationBuilder.CreateIndex(
            name: "IX_supports_area_id",
            schema: "potager",
            table: "supports",
            column: "area_id");

        migrationBuilder.CreateIndex(
            name: "IX_supports_bed_id",
            schema: "potager",
            table: "supports",
            column: "bed_id");

        migrationBuilder.AddForeignKey(
            name: "FK_plantings_supports_support_id",
            schema: "potager",
            table: "plantings",
            column: "support_id",
            principalSchema: "potager",
            principalTable: "supports",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        // A family's own plants, those it has renamed, and beans, which may be bush, are asked about when they're next planted.
        // In a garden in use so are the others that climb, and nothing is said of what's already growing.
        migrationBuilder.Sql("""
            CREATE TEMP TABLE in_use ON COMMIT DROP AS SELECT 1 WHERE EXISTS (SELECT 1 FROM potager.beds) OR EXISTS (SELECT 1 FROM potager.plantings) OR EXISTS (SELECT 1 FROM potager.harvests) OR EXISTS (SELECT 1 FROM potager.seed_packets) OR EXISTS (SELECT 1 FROM potager.plants WHERE chosen);
            UPDATE potager.plants SET climbs = false WHERE key NOT IN ('beans', 'cucumbers', 'snow peas', 'tomatoes') AND name_key = key;
            UPDATE potager.plants SET climbs = true WHERE key IN ('cucumbers', 'snow peas', 'tomatoes') AND name_key = key AND NOT EXISTS (SELECT 1 FROM in_use);
            UPDATE potager.plants SET height_cm = 180 WHERE key = 'tomatoes' AND name_key = key AND NOT EXISTS (SELECT 1 FROM in_use);
            UPDATE potager.plantings SET before_supports = true WHERE finished_on IS NULL;
            DROP TABLE in_use;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_plantings_supports_support_id",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropTable(
            name: "supports",
            schema: "potager");

        migrationBuilder.DropIndex(
            name: "IX_plantings_support_id",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "climbs",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "height_cm",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "before_supports",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "support_id",
            schema: "potager",
            table: "plantings");
    }
}
