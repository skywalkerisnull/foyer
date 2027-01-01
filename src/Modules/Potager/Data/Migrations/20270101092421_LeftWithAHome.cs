using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20270101092421_LeftWithAHome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_grounds_name_key",
            schema: "potager",
            table: "grounds");

        migrationBuilder.DropIndex(
            name: "IX_beds_name_key",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropIndex(
            name: "IX_areas_name_key",
            schema: "potager",
            table: "areas");

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "potager",
            table: "supports",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "added_at",
            schema: "potager",
            table: "grounds",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "potager",
            table: "grounds",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "potager",
            table: "chores",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "potager",
            table: "chore_records",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "potager",
            table: "beds",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "potager",
            table: "areas",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "beds_before_move",
            schema: "potager",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: false),
                area_id = table.Column<Guid>(type: "uuid", nullable: true),
                x_cm = table.Column<int>(type: "integer", nullable: true),
                y_cm = table.Column<int>(type: "integer", nullable: true),
                turn_deg = table.Column<short>(type: "smallint", nullable: true),
                water_factor = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                made_revision = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_beds_before_move", x => new { x.move_id, x.bed_id });
                table.ForeignKey(
                    name: "FK_beds_before_move_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "months_before_move",
            schema: "potager",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                plant_id = table.Column<Guid>(type: "uuid", nullable: false),
                sow_from = table.Column<short>(type: "smallint", nullable: true),
                sow_to = table.Column<short>(type: "smallint", nullable: true),
                months_for = table.Column<short>(type: "smallint", nullable: true),
                source = table.Column<string>(type: "text", nullable: false),
                note = table.Column<string>(type: "text", nullable: false),
                made_revision = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_months_before_move", x => new { x.move_id, x.plant_id });
                table.ForeignKey(
                    name: "FK_months_before_move_plants_plant_id",
                    column: x => x.plant_id,
                    principalSchema: "potager",
                    principalTable: "plants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "moved",
            schema: "potager",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_moved", x => x.move_id);
            });

        migrationBuilder.CreateTable(
            name: "moving_answers",
            schema: "potager",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false),
                way = table.Column<short>(type: "smallint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_moving_answers", x => new { x.move_id, x.thing_id });
                table.CheckConstraint("ck_moving_answers_way", "way BETWEEN 1 AND 3");
            });

        migrationBuilder.CreateTable(
            name: "plantings_before_move",
            schema: "potager",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_id = table.Column<Guid>(type: "uuid", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                support_id = table.Column<Guid>(type: "uuid", nullable: true),
                ended_on = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plantings_before_move", x => new { x.move_id, x.planting_id });
                table.ForeignKey(
                    name: "FK_plantings_before_move_plantings_planting_id",
                    column: x => x.planting_id,
                    principalSchema: "potager",
                    principalTable: "plantings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_supports_left_with",
            schema: "potager",
            table: "supports",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_grounds_left_with",
            schema: "potager",
            table: "grounds",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_grounds_name_key",
            schema: "potager",
            table: "grounds",
            column: "name_key",
            unique: true,
            filter: "left_with IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_chores_left_with",
            schema: "potager",
            table: "chores",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_left_with",
            schema: "potager",
            table: "chore_records",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_beds_left_with",
            schema: "potager",
            table: "beds",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_beds_name_key",
            schema: "potager",
            table: "beds",
            column: "name_key",
            unique: true,
            filter: "left_with IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_areas_left_with",
            schema: "potager",
            table: "areas",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_areas_name_key",
            schema: "potager",
            table: "areas",
            column: "name_key",
            unique: true,
            filter: "left_with IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_beds_before_move_bed_id",
            schema: "potager",
            table: "beds_before_move",
            column: "bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_months_before_move_plant_id",
            schema: "potager",
            table: "months_before_move",
            column: "plant_id");

        migrationBuilder.CreateIndex(
            name: "IX_plantings_before_move_planting_id",
            schema: "potager",
            table: "plantings_before_move",
            column: "planting_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "beds_before_move",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "months_before_move",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "moved",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "moving_answers",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "plantings_before_move",
            schema: "potager");

        migrationBuilder.DropIndex(
            name: "IX_supports_left_with",
            schema: "potager",
            table: "supports");

        migrationBuilder.DropIndex(
            name: "IX_grounds_left_with",
            schema: "potager",
            table: "grounds");

        migrationBuilder.DropIndex(
            name: "IX_grounds_name_key",
            schema: "potager",
            table: "grounds");

        migrationBuilder.DropIndex(
            name: "IX_chores_left_with",
            schema: "potager",
            table: "chores");

        migrationBuilder.DropIndex(
            name: "IX_chore_records_left_with",
            schema: "potager",
            table: "chore_records");

        migrationBuilder.DropIndex(
            name: "IX_beds_left_with",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropIndex(
            name: "IX_beds_name_key",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropIndex(
            name: "IX_areas_left_with",
            schema: "potager",
            table: "areas");

        migrationBuilder.DropIndex(
            name: "IX_areas_name_key",
            schema: "potager",
            table: "areas");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "potager",
            table: "supports");

        migrationBuilder.DropColumn(
            name: "added_at",
            schema: "potager",
            table: "grounds");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "potager",
            table: "grounds");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "potager",
            table: "chores");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "potager",
            table: "chore_records");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "potager",
            table: "beds");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "potager",
            table: "areas");

        migrationBuilder.CreateIndex(
            name: "IX_grounds_name_key",
            schema: "potager",
            table: "grounds",
            column: "name_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_beds_name_key",
            schema: "potager",
            table: "beds",
            column: "name_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_areas_name_key",
            schema: "potager",
            table: "areas",
            column: "name_key",
            unique: true);
    }
}
