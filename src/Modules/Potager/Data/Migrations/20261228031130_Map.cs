using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228031130_Map : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_kind",
            schema: "potager",
            table: "beds");

        migrationBuilder.AddColumn<int>(
            name: "length_cm",
            schema: "potager",
            table: "beds",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "shape",
            schema: "potager",
            table: "beds",
            type: "smallint",
            nullable: false,
            defaultValue: (short)1);

        migrationBuilder.AddColumn<short>(
            name: "turn_deg",
            schema: "potager",
            table: "beds",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "width_cm",
            schema: "potager",
            table: "beds",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "x_cm",
            schema: "potager",
            table: "beds",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "y_cm",
            schema: "potager",
            table: "beds",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "garden",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                width_cm = table.Column<int>(type: "integer", nullable: false),
                length_cm = table.Column<int>(type: "integer", nullable: false),
                north_deg = table.Column<short>(type: "smallint", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_garden", x => x.id);
                table.CheckConstraint("ck_garden_north", "north_deg BETWEEN 0 AND 359");
                table.CheckConstraint("ck_garden_one", "id = 1");
                table.CheckConstraint("ck_garden_size", "width_cm BETWEEN 100 AND 20000 AND length_cm BETWEEN 100 AND 20000");
            });

        migrationBuilder.CreateTable(
            name: "map_moves",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: false),
                moved_by = table.Column<Guid>(type: "uuid", nullable: false),
                moved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                added = table.Column<bool>(type: "boolean", nullable: false),
                shape = table.Column<short>(type: "smallint", nullable: false),
                width_cm = table.Column<int>(type: "integer", nullable: true),
                length_cm = table.Column<int>(type: "integer", nullable: true),
                x_cm = table.Column<int>(type: "integer", nullable: true),
                y_cm = table.Column<int>(type: "integer", nullable: true),
                turn_deg = table.Column<short>(type: "smallint", nullable: true),
                from_revision = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                made_revision = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_map_moves", x => x.id);
                table.ForeignKey(
                    name: "FK_map_moves_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_map_moves_people_moved_by",
                    column: x => x.moved_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        // Pots and trees are round.
        migrationBuilder.Sql("UPDATE potager.beds SET shape = 2 WHERE kind IN (2, 3)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_kind",
            schema: "potager",
            table: "beds",
            sql: "kind BETWEEN 1 AND 4");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_measured",
            schema: "potager",
            table: "beds",
            sql: "(width_cm IS NULL) = (length_cm IS NULL) AND width_cm BETWEEN 10 AND 5000 AND length_cm BETWEEN 10 AND 5000");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_placed",
            schema: "potager",
            table: "beds",
            sql: "num_nulls(x_cm, y_cm, turn_deg) IN (0, 3) AND (x_cm IS NULL OR width_cm IS NOT NULL) AND turn_deg BETWEEN 0 AND 345 AND turn_deg % 15 = 0");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_shape",
            schema: "potager",
            table: "beds",
            sql: "shape BETWEEN 1 AND 2 AND (shape = 1 OR width_cm IS NOT DISTINCT FROM length_cm)");

        migrationBuilder.CreateIndex(
            name: "IX_map_moves_bed_id",
            schema: "potager",
            table: "map_moves",
            column: "bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_map_moves_moved_by_moved_at",
            schema: "potager",
            table: "map_moves",
            columns: new[] { "moved_by", "moved_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "garden",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "map_moves",
            schema: "potager");

        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_kind",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_measured",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_placed",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_shape",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "length_cm",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "shape",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "turn_deg",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "width_cm",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "x_cm",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "y_cm",
            schema: "potager",
            table: "beds");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_kind",
            schema: "potager",
            table: "beds",
            sql: "kind BETWEEN 1 AND 3");
    }
}
