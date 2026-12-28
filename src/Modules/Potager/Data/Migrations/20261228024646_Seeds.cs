using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228024646_Seeds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "seed_keeps_years",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "came_up",
            schema: "potager",
            table: "plantings",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<Guid>(
            name: "packet_id",
            schema: "potager",
            table: "plantings",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "seeds_used",
            schema: "potager",
            table: "plantings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "variety",
            schema: "potager",
            table: "plantings",
            type: "character varying(60)",
            maxLength: 60,
            nullable: false,
            defaultValue: "");

        migrationBuilder.CreateTable(
            name: "seed_packets",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                plant_id = table.Column<Guid>(type: "uuid", nullable: false),
                variety = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                origin = table.Column<short>(type: "smallint", nullable: false),
                supplier = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                packed_on = table.Column<DateOnly>(type: "date", nullable: true),
                use_by = table.Column<DateOnly>(type: "date", nullable: true),
                amount_left = table.Column<short>(type: "smallint", nullable: false),
                seeds_left = table.Column<int>(type: "integer", nullable: true),
                kept_in = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                depth_mm = table.Column<short>(type: "smallint", nullable: true),
                spacing_cm = table.Column<short>(type: "smallint", nullable: true),
                row_spacing_cm = table.Column<short>(type: "smallint", nullable: true),
                days_from = table.Column<short>(type: "smallint", nullable: true),
                days_to = table.Column<short>(type: "smallint", nullable: true),
                saved_from = table.Column<Guid>(type: "uuid", nullable: true),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                added_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_seed_packets", x => x.id);
                table.CheckConstraint("ck_seed_packets_left", "amount_left BETWEEN 1 AND 4 AND (seeds_left IS NULL OR (seeds_left > 0 AND amount_left < 4))");
                table.CheckConstraint("ck_seed_packets_origin", "origin BETWEEN 1 AND 3");
                table.ForeignKey(
                    name: "FK_seed_packets_people_added_by",
                    column: x => x.added_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_seed_packets_plantings_saved_from",
                    column: x => x.saved_from,
                    principalSchema: "potager",
                    principalTable: "plantings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_seed_packets_plants_plant_id",
                    column: x => x.plant_id,
                    principalSchema: "potager",
                    principalTable: "plants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_plants_seed",
            schema: "potager",
            table: "plants",
            sql: "seed_keeps_years BETWEEN 1 AND 50");

        migrationBuilder.CreateIndex(
            name: "IX_plantings_packet_id",
            schema: "potager",
            table: "plantings",
            column: "packet_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_plantings_came_up",
            schema: "potager",
            table: "plantings",
            sql: "came_up BETWEEN 0 AND 3");

        migrationBuilder.AddCheckConstraint(
            name: "ck_plantings_seeds",
            schema: "potager",
            table: "plantings",
            sql: "seeds_used > 0");

        migrationBuilder.CreateIndex(
            name: "IX_seed_packets_added_by",
            schema: "potager",
            table: "seed_packets",
            column: "added_by");

        migrationBuilder.CreateIndex(
            name: "IX_seed_packets_plant_id",
            schema: "potager",
            table: "seed_packets",
            column: "plant_id");

        migrationBuilder.CreateIndex(
            name: "IX_seed_packets_saved_from",
            schema: "potager",
            table: "seed_packets",
            column: "saved_from");

        migrationBuilder.AddForeignKey(
            name: "FK_plantings_seed_packets_packet_id",
            schema: "potager",
            table: "plantings",
            column: "packet_id",
            principalSchema: "potager",
            principalTable: "seed_packets",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        // How long the starting plants' seed keeps, but not of one that's been renamed, perhaps to something else. from here on they're the family's.
        migrationBuilder.Sql("""
            UPDATE potager.plants p SET seed_keeps_years = k.years FROM (VALUES
                ('018f0000-0000-7000-8000-000000000002'::uuid, 'beans', 3),
                ('018f0000-0000-7000-8000-000000000003'::uuid, 'beetroot', 4),
                ('018f0000-0000-7000-8000-000000000004'::uuid, 'broccoli', 3),
                ('018f0000-0000-7000-8000-000000000005'::uuid, 'capsicums', 2),
                ('018f0000-0000-7000-8000-000000000006'::uuid, 'carrots', 3),
                ('018f0000-0000-7000-8000-000000000008'::uuid, 'cucumbers', 5),
                ('018f0000-0000-7000-8000-000000000010'::uuid, 'lettuce', 1),
                ('018f0000-0000-7000-8000-000000000012'::uuid, 'parsley', 1),
                ('018f0000-0000-7000-8000-000000000014'::uuid, 'pumpkins', 4),
                ('018f0000-0000-7000-8000-000000000015'::uuid, 'radishes', 4),
                ('018f0000-0000-7000-8000-000000000016'::uuid, 'silverbeet', 4),
                ('018f0000-0000-7000-8000-000000000017'::uuid, 'snow peas', 3),
                ('018f0000-0000-7000-8000-000000000019'::uuid, 'sweet corn', 2),
                ('018f0000-0000-7000-8000-000000000021'::uuid, 'tomatoes', 4),
                ('018f0000-0000-7000-8000-000000000022'::uuid, 'zucchini', 4)) AS k (id, name_key, years)
            WHERE p.id = k.id AND p.name_key = k.name_key;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_plantings_seed_packets_packet_id",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropTable(
            name: "seed_packets",
            schema: "potager");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plants_seed",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropIndex(
            name: "IX_plantings_packet_id",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plantings_came_up",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plantings_seeds",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "seed_keeps_years",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "came_up",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "packet_id",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "seeds_used",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "variety",
            schema: "potager",
            table: "plantings");
    }
}
