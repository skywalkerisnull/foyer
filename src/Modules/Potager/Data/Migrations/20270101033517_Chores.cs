using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20270101033517_Chores : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "keep_off_hours",
            schema: "potager",
            table: "sprays",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "keep_off_until_dry",
            schema: "potager",
            table: "sprays",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<short>(
            name: "keep_off_hours",
            schema: "potager",
            table: "spray_products",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "keep_off_until_dry",
            schema: "potager",
            table: "spray_products",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "grounds",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                name_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                area_id = table.Column<Guid>(type: "uuid", nullable: true),
                x1_cm = table.Column<int>(type: "integer", nullable: true),
                y1_cm = table.Column<int>(type: "integer", nullable: true),
                x2_cm = table.Column<int>(type: "integer", nullable: true),
                y2_cm = table.Column<int>(type: "integer", nullable: true),
                round = table.Column<bool>(type: "boolean", nullable: false),
                square_metres = table.Column<int>(type: "integer", nullable: true),
                length_cm = table.Column<int>(type: "integer", nullable: true),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_grounds", x => x.id);
                table.CheckConstraint("ck_grounds_kind", "kind BETWEEN 1 AND 2 AND (kind = 1 OR NOT round)");
                table.CheckConstraint("ck_grounds_measured", "(square_metres IS NULL OR (kind = 1 AND square_metres BETWEEN 1 AND 100000)) AND (length_cm IS NULL OR (kind = 2 AND length_cm BETWEEN 10 AND 100000))");
                table.CheckConstraint("ck_grounds_place", "num_nulls(area_id, x1_cm, y1_cm, x2_cm, y2_cm) IN (0, 5)");
                table.ForeignKey(
                    name: "FK_grounds_areas_area_id",
                    column: x => x.area_id,
                    principalSchema: "potager",
                    principalTable: "areas",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "chores",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                ground_id = table.Column<Guid>(type: "uuid", nullable: true),
                bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                area_id = table.Column<Guid>(type: "uuid", nullable: true),
                every_count = table.Column<short>(type: "smallint", nullable: true),
                every_unit = table.Column<short>(type: "smallint", nullable: true),
                months = table.Column<short>(type: "smallint", nullable: false),
                other_count = table.Column<short>(type: "smallint", nullable: true),
                other_unit = table.Column<short>(type: "smallint", nullable: true),
                once = table.Column<DateOnly>(type: "date", nullable: true),
                started_on = table.Column<DateOnly>(type: "date", nullable: false),
                put_off_to = table.Column<DateOnly>(type: "date", nullable: true),
                put_off_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                wants = table.Column<short>(type: "smallint", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                steps = table.Column<string[]>(type: "text[]", nullable: false),
                tools = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                makes_waste = table.Column<bool>(type: "boolean", nullable: false),
                product = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                water_in = table.Column<bool>(type: "boolean", nullable: false),
                spray_product_id = table.Column<Guid>(type: "uuid", nullable: true),
                booked_on = table.Column<DateOnly>(type: "date", nullable: true),
                booked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                booked_from = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                booked_to = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                booked_who = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                booked_phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                booked_note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_chores", x => x.id);
                table.CheckConstraint("ck_chores_about", "num_nonnulls(ground_id, bed_id, area_id) <= 1");
                table.CheckConstraint("ck_chores_booked", "(booked_on IS NULL) = (booked_at IS NULL) AND (booked_on IS NOT NULL OR booked_from IS NULL) AND (booked_to IS NULL OR booked_from < booked_to)");
                table.CheckConstraint("ck_chores_every", "(every_count IS NULL) = (every_unit IS NULL) AND (every_count IS NULL OR once IS NULL) AND every_count BETWEEN 1 AND 365 AND every_unit BETWEEN 1 AND 3");
                table.CheckConstraint("ck_chores_kind", "kind BETWEEN 1 AND 8");
                table.CheckConstraint("ck_chores_months", "months BETWEEN 0 AND 4095 AND (months = 0 OR every_count IS NOT NULL)");
                table.CheckConstraint("ck_chores_other", "(other_count IS NULL) = (other_unit IS NULL) AND (other_count IS NULL OR months > 0) AND other_count BETWEEN 1 AND 365 AND other_unit BETWEEN 1 AND 3");
                table.CheckConstraint("ck_chores_put_off", "(put_off_to IS NULL) = (put_off_at IS NULL)");
                table.CheckConstraint("ck_chores_wants", "wants BETWEEN 0 AND 15");
                table.ForeignKey(
                    name: "FK_chores_areas_area_id",
                    column: x => x.area_id,
                    principalSchema: "potager",
                    principalTable: "areas",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_chores_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_chores_grounds_ground_id",
                    column: x => x.ground_id,
                    principalSchema: "potager",
                    principalTable: "grounds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_chores_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_chores_spray_products_spray_product_id",
                    column: x => x.spray_product_id,
                    principalSchema: "potager",
                    principalTable: "spray_products",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "spray_grounds",
            schema: "potager",
            columns: table => new
            {
                spray_id = table.Column<Guid>(type: "uuid", nullable: false),
                ground_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_spray_grounds", x => new { x.spray_id, x.ground_id });
                table.ForeignKey(
                    name: "FK_spray_grounds_grounds_ground_id",
                    column: x => x.ground_id,
                    principalSchema: "potager",
                    principalTable: "grounds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_spray_grounds_sprays_spray_id",
                    column: x => x.spray_id,
                    principalSchema: "potager",
                    principalTable: "sprays",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "chore_records",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                chore_id = table.Column<Guid>(type: "uuid", nullable: true),
                ground_id = table.Column<Guid>(type: "uuid", nullable: true),
                bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                area_id = table.Column<Guid>(type: "uuid", nullable: true),
                kind = table.Column<short>(type: "smallint", nullable: false),
                title = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                done_on = table.Column<DateOnly>(type: "date", nullable: false),
                counts_from = table.Column<DateOnly>(type: "date", nullable: false),
                skipped = table.Column<bool>(type: "boolean", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                who = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                product = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                amount = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                water_in = table.Column<bool>(type: "boolean", nullable: false),
                watered_on = table.Column<DateOnly>(type: "date", nullable: true),
                spray_id = table.Column<Guid>(type: "uuid", nullable: true),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_chore_records", x => x.id);
                table.CheckConstraint("ck_chore_records_watered", "watered_on IS NULL OR water_in");
                table.ForeignKey(
                    name: "FK_chore_records_areas_area_id",
                    column: x => x.area_id,
                    principalSchema: "potager",
                    principalTable: "areas",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_chore_records_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_chore_records_chores_chore_id",
                    column: x => x.chore_id,
                    principalSchema: "potager",
                    principalTable: "chores",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_chore_records_grounds_ground_id",
                    column: x => x.ground_id,
                    principalSchema: "potager",
                    principalTable: "grounds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_chore_records_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_chore_records_people_recorded_by",
                    column: x => x.recorded_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_chore_records_sprays_spray_id",
                    column: x => x.spray_id,
                    principalSchema: "potager",
                    principalTable: "sprays",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_spray_products_keep_off",
            schema: "potager",
            table: "spray_products",
            sql: "keep_off_hours BETWEEN 1 AND 336");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_area_id",
            schema: "potager",
            table: "chore_records",
            column: "area_id");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_bed_id",
            schema: "potager",
            table: "chore_records",
            column: "bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_chore_id_done_on",
            schema: "potager",
            table: "chore_records",
            columns: new[] { "chore_id", "done_on" });

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_ground_id",
            schema: "potager",
            table: "chore_records",
            column: "ground_id");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_person_id",
            schema: "potager",
            table: "chore_records",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_recorded_by",
            schema: "potager",
            table: "chore_records",
            column: "recorded_by");

        migrationBuilder.CreateIndex(
            name: "IX_chore_records_spray_id",
            schema: "potager",
            table: "chore_records",
            column: "spray_id");

        migrationBuilder.CreateIndex(
            name: "IX_chores_area_id",
            schema: "potager",
            table: "chores",
            column: "area_id");

        migrationBuilder.CreateIndex(
            name: "IX_chores_bed_id",
            schema: "potager",
            table: "chores",
            column: "bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_chores_ground_id",
            schema: "potager",
            table: "chores",
            column: "ground_id");

        migrationBuilder.CreateIndex(
            name: "IX_chores_person_id",
            schema: "potager",
            table: "chores",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_chores_spray_product_id",
            schema: "potager",
            table: "chores",
            column: "spray_product_id");

        migrationBuilder.CreateIndex(
            name: "IX_grounds_area_id",
            schema: "potager",
            table: "grounds",
            column: "area_id");

        migrationBuilder.CreateIndex(
            name: "IX_grounds_name_key",
            schema: "potager",
            table: "grounds",
            column: "name_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_spray_grounds_ground_id",
            schema: "potager",
            table: "spray_grounds",
            column: "ground_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "chore_records",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "spray_grounds",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "chores",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "grounds",
            schema: "potager");

        migrationBuilder.DropCheckConstraint(
            name: "ck_spray_products_keep_off",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropColumn(
            name: "keep_off_hours",
            schema: "potager",
            table: "sprays");

        migrationBuilder.DropColumn(
            name: "keep_off_until_dry",
            schema: "potager",
            table: "sprays");

        migrationBuilder.DropColumn(
            name: "keep_off_hours",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropColumn(
            name: "keep_off_until_dry",
            schema: "potager",
            table: "spray_products");
    }
}
