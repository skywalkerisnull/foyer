using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261227104055_Garden : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "potager");

        migrationBuilder.CreateTable(
            name: "beds",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                name_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                size = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                sun = table.Column<short>(type: "smallint", nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                water_every_days = table.Column<short>(type: "smallint", nullable: true),
                feed_every_weeks = table.Column<short>(type: "smallint", nullable: true),
                added_on = table.Column<DateOnly>(type: "date", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_beds", x => x.id);
                table.CheckConstraint("ck_beds_feed", "feed_every_weeks BETWEEN 1 AND 52");
                table.CheckConstraint("ck_beds_kind", "kind BETWEEN 1 AND 3");
                table.CheckConstraint("ck_beds_sun", "sun BETWEEN 0 AND 3");
                table.CheckConstraint("ck_beds_water", "water_every_days BETWEEN 1 AND 60");
            });

        migrationBuilder.CreateTable(
            name: "job_ticks",
            schema: "potager",
            columns: table => new
            {
                kind = table.Column<short>(type: "smallint", nullable: false),
                about = table.Column<Guid>(type: "uuid", nullable: false),
                done_on = table.Column<DateOnly>(type: "date", nullable: false),
                done_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_job_ticks", x => new { x.kind, x.about, x.done_on });
                table.CheckConstraint("ck_job_ticks_kind", "kind BETWEEN 1 AND 4");
                table.ForeignKey(
                    name: "FK_job_ticks_people_done_by",
                    column: x => x.done_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "plants",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                name_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                chosen = table.Column<bool>(type: "boolean", nullable: false),
                start = table.Column<short>(type: "smallint", nullable: false),
                sow_from = table.Column<short>(type: "smallint", nullable: true),
                sow_to = table.Column<short>(type: "smallint", nullable: true),
                days_from = table.Column<short>(type: "smallint", nullable: true),
                days_to = table.Column<short>(type: "smallint", nullable: true),
                spacing_from_cm = table.Column<short>(type: "smallint", nullable: true),
                spacing_to_cm = table.Column<short>(type: "smallint", nullable: true),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                pantry_note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: ""),
                pantry_picked_on = table.Column<DateOnly>(type: "date", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plants", x => x.id);
                table.CheckConstraint("ck_plants_start", "start BETWEEN 0 AND 4");
                table.CheckConstraint("ck_plants_window", "(sow_from IS NULL) = (sow_to IS NULL) AND sow_from BETWEEN 1 AND 12 AND sow_to BETWEEN 1 AND 12");
            });

        migrationBuilder.CreateTable(
            name: "plantings",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                plant_id = table.Column<Guid>(type: "uuid", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: true),
                started_on = table.Column<DateOnly>(type: "date", nullable: false),
                start = table.Column<short>(type: "smallint", nullable: false),
                ready_on = table.Column<DateOnly>(type: "date", nullable: true),
                finished_on = table.Column<DateOnly>(type: "date", nullable: true),
                outcome = table.Column<short>(type: "smallint", nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plantings", x => x.id);
                table.CheckConstraint("ck_plantings_outcome", "outcome BETWEEN 0 AND 3");
                table.ForeignKey(
                    name: "FK_plantings_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_plantings_plants_plant_id",
                    column: x => x.plant_id,
                    principalSchema: "potager",
                    principalTable: "plants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "harvests",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                plant_id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_id = table.Column<Guid>(type: "uuid", nullable: true),
                picked_on = table.Column<DateOnly>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                unit = table.Column<short>(type: "smallint", nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                picked_by = table.Column<Guid>(type: "uuid", nullable: true),
                pantry_wanted = table.Column<bool>(type: "boolean", nullable: false),
                in_pantry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_harvests", x => x.id);
                table.CheckConstraint("ck_harvests_amount", "amount > 0");
                table.CheckConstraint("ck_harvests_unit", "unit BETWEEN 1 AND 4");
                table.ForeignKey(
                    name: "FK_harvests_people_picked_by",
                    column: x => x.picked_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_harvests_plantings_planting_id",
                    column: x => x.planting_id,
                    principalSchema: "potager",
                    principalTable: "plantings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_harvests_plants_plant_id",
                    column: x => x.plant_id,
                    principalSchema: "potager",
                    principalTable: "plants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_beds_name_key",
            schema: "potager",
            table: "beds",
            column: "name_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_harvests_picked_by",
            schema: "potager",
            table: "harvests",
            column: "picked_by");

        migrationBuilder.CreateIndex(
            name: "IX_harvests_picked_on",
            schema: "potager",
            table: "harvests",
            column: "picked_on");

        migrationBuilder.CreateIndex(
            name: "IX_harvests_plant_id",
            schema: "potager",
            table: "harvests",
            column: "plant_id");

        migrationBuilder.CreateIndex(
            name: "IX_harvests_planting_id",
            schema: "potager",
            table: "harvests",
            column: "planting_id");

        migrationBuilder.CreateIndex(
            name: "IX_job_ticks_done_by",
            schema: "potager",
            table: "job_ticks",
            column: "done_by");

        migrationBuilder.CreateIndex(
            name: "IX_plantings_bed_id",
            schema: "potager",
            table: "plantings",
            column: "bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_plantings_plant_id",
            schema: "potager",
            table: "plantings",
            column: "plant_id");

        migrationBuilder.CreateIndex(
            name: "IX_plantings_ready_on",
            schema: "potager",
            table: "plantings",
            column: "ready_on");

        migrationBuilder.CreateIndex(
            name: "IX_plants_name_key",
            schema: "potager",
            table: "plants",
            column: "name_key",
            unique: true);

        // What a new garden starts with, once: from then on every value is the family's.
        migrationBuilder.Sql("""
            INSERT INTO potager.plants (id, name, name_key, chosen, start, sow_from, sow_to, days_from, days_to, spacing_from_cm, spacing_to_cm, note, source, updated_at) VALUES
            ('018f0000-0000-7000-8000-000000000001', 'Basil', 'basil', false, 2, 8, 2, 60, 90, 20, 25, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000002', 'Beans', 'beans', false, 1, 8, 3, 60, 90, 10, 20, 'These figures are for climbing beans. Seedlings can go in until April.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000003', 'Beetroot', 'beetroot', false, 1, 1, 12, 60, NULL, 20, 30, '', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000004', 'Broccoli', 'broccoli', false, 2, 2, 3, 60, 120, 35, 50, 'Seedlings can go in until May.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000005', 'Capsicums', 'capsicums', false, 2, 8, 1, 60, 90, 20, 50, 'Seedlings can go in until February.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000006', 'Carrots', 'carrots', false, 1, 2, 11, 90, 120, 5, 30, '', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000007', 'Coriander', 'coriander', false, 1, 4, 5, 60, NULL, 45, NULL, 'It can be sown again in August.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000008', 'Cucumbers', 'cucumbers', false, 2, 8, 2, 60, NULL, 40, 60, 'Seedlings can go in until March.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000009', 'Garlic', 'garlic', false, 4, 3, 6, 120, 180, 10, 12, '', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000010', 'Lettuce', 'lettuce', false, 2, 1, 12, 56, NULL, 20, 30, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000011', 'Mint', 'mint', false, 2, 7, 11, 60, 90, 30, NULL, 'Seedlings can go in until December.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000012', 'Parsley', 'parsley', false, 2, 3, 5, 60, 150, 20, 30, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000013', 'Potatoes', 'potatoes', false, 4, 5, 9, 120, 150, 30, 40, '', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000014', 'Pumpkins', 'pumpkins', false, 1, 8, 2, 120, 150, 90, 120, 'Seedlings can go in until March.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000015', 'Radishes', 'radishes', false, 1, 1, 12, 42, NULL, 10, NULL, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000016', 'Silverbeet', 'silverbeet', false, 2, 1, 12, 60, 90, 15, 30, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000017', 'Snow peas', 'snow peas', false, 1, 4, 7, 90, NULL, 8, 10, 'Seedlings can go in until August.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000018', 'Strawberries', 'strawberries', false, 3, 4, 8, 90, NULL, 30, 100, '', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000019', 'Sweet corn', 'sweet corn', false, 1, 8, 2, 90, NULL, 20, 30, 'Seedlings can go in until March.', 'Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000020', 'Sweet potatoes', 'sweet potatoes', false, 4, 11, 12, 180, NULL, 40, 60, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000021', 'Tomatoes', 'tomatoes', false, 2, 1, 12, 90, 120, 40, 60, '', 'Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia', now()),
            ('018f0000-0000-7000-8000-000000000022', 'Zucchini', 'zucchini', false, 2, 8, 2, 60, NULL, 50, 90, 'Seedlings can go in until March.', 'Gardenate, sub-tropical Australia', now());
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "harvests",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "job_ticks",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "plantings",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "beds",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "plants",
            schema: "potager");
    }
}
