using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228180022_Advice : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "frost",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<string>(
            name: "key",
            schema: "potager",
            table: "plants",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "min_soil_c",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "months_for",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "sow_every_days",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "frost_nights",
            schema: "potager",
            columns: table => new
            {
                night = table.Column<DateOnly>(type: "date", nullable: false),
                subject = table.Column<string>(type: "text", nullable: false),
                called_off = table.Column<bool>(type: "boolean", nullable: false),
                again = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_frost_nights", x => new { x.night, x.subject });
            });

        migrationBuilder.CreateTable(
            name: "plant_months",
            schema: "potager",
            columns: table => new
            {
                plant_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                climate = table.Column<short>(type: "smallint", nullable: false),
                sow_from = table.Column<short>(type: "smallint", nullable: false),
                sow_to = table.Column<short>(type: "smallint", nullable: false),
                source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plant_months", x => new { x.plant_key, x.climate });
                table.CheckConstraint("ck_plant_months_climate", "climate BETWEEN 1 AND 5");
                table.CheckConstraint("ck_plant_months_window", "sow_from BETWEEN 1 AND 12 AND sow_to BETWEEN 1 AND 12");
            });

        migrationBuilder.CreateTable(
            name: "sow_notices",
            schema: "potager",
            columns: table => new
            {
                plant_id = table.Column<Guid>(type: "uuid", nullable: false),
                subject = table.Column<string>(type: "text", nullable: false),
                from_on = table.Column<DateOnly>(type: "date", nullable: false),
                last_weeks = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sow_notices", x => new { x.plant_id, x.subject, x.from_on, x.last_weeks });
                table.ForeignKey(
                    name: "FK_sow_notices_plants_plant_id",
                    column: x => x.plant_id,
                    principalSchema: "potager",
                    principalTable: "plants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_plants_key",
            schema: "potager",
            table: "plants",
            column: "key",
            unique: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_plants_frost",
            schema: "potager",
            table: "plants",
            sql: "frost BETWEEN 0 AND 3");

        migrationBuilder.AddCheckConstraint(
            name: "ck_plants_months_for",
            schema: "potager",
            table: "plants",
            sql: "months_for BETWEEN 1 AND 5");

        migrationBuilder.AddCheckConstraint(
            name: "ck_plants_sowing",
            schema: "potager",
            table: "plants",
            sql: "sow_every_days BETWEEN 1 AND 365 AND min_soil_c BETWEEN 1 AND 40");

        // What frost and cold soil do to the starting plants, and which are sown again and again. Not to one that's been renamed, perhaps to something else. from here on they're the family's.
        migrationBuilder.Sql("""
            UPDATE potager.plants p SET key = k.name_key, frost = k.frost, min_soil_c = k.soil, sow_every_days = k.every FROM (VALUES
                ('018f0000-0000-7000-8000-000000000001'::uuid, 'basil', 1, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000002'::uuid, 'beans', 1, 16, NULL::int),
                ('018f0000-0000-7000-8000-000000000003'::uuid, 'beetroot', 2, 4, 14),
                ('018f0000-0000-7000-8000-000000000004'::uuid, 'broccoli', 3, 4, NULL::int),
                ('018f0000-0000-7000-8000-000000000005'::uuid, 'capsicums', 1, 16, NULL::int),
                ('018f0000-0000-7000-8000-000000000006'::uuid, 'carrots', 2, 4, 21),
                ('018f0000-0000-7000-8000-000000000007'::uuid, 'coriander', 0, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000008'::uuid, 'cucumbers', 1, 16, 21),
                ('018f0000-0000-7000-8000-000000000009'::uuid, 'garlic', 2, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000010'::uuid, 'lettuce', 2, NULL::int, 10),
                ('018f0000-0000-7000-8000-000000000011'::uuid, 'mint', 3, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000012'::uuid, 'parsley', 2, 4, NULL::int),
                ('018f0000-0000-7000-8000-000000000013'::uuid, 'potatoes', 1, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000014'::uuid, 'pumpkins', 1, 16, NULL::int),
                ('018f0000-0000-7000-8000-000000000015'::uuid, 'radishes', 2, 4, 7),
                ('018f0000-0000-7000-8000-000000000016'::uuid, 'silverbeet', 2, 4, 30),
                ('018f0000-0000-7000-8000-000000000017'::uuid, 'snow peas', 2, 4, 10),
                ('018f0000-0000-7000-8000-000000000018'::uuid, 'strawberries', 0, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000019'::uuid, 'sweet corn', 1, 10, 10),
                ('018f0000-0000-7000-8000-000000000020'::uuid, 'sweet potatoes', 1, NULL::int, NULL::int),
                ('018f0000-0000-7000-8000-000000000021'::uuid, 'tomatoes', 1, 10, NULL::int),
                ('018f0000-0000-7000-8000-000000000022'::uuid, 'zucchini', 1, 16, 30)) AS k (id, name_key, frost, soil, every)
            WHERE p.id = k.id AND p.name_key = k.name_key;
            """);

        // Whose months they have: the subtropics' (2), if they're still those it came with, which are here to know it by and are advice to nobody. The rest are the family's.
        migrationBuilder.Sql("""
            UPDATE potager.plants p SET months_for = 2 FROM (VALUES
                ('basil', 8, 2),
                ('beans', 8, 3),
                ('beetroot', 1, 12),
                ('broccoli', 2, 3),
                ('capsicums', 8, 1),
                ('carrots', 2, 11),
                ('coriander', 4, 5),
                ('cucumbers', 8, 2),
                ('garlic', 3, 6),
                ('lettuce', 1, 12),
                ('mint', 7, 11),
                ('parsley', 3, 5),
                ('potatoes', 5, 9),
                ('pumpkins', 8, 2),
                ('radishes', 1, 12),
                ('silverbeet', 1, 12),
                ('snow peas', 4, 7),
                ('strawberries', 4, 8),
                ('sweet corn', 8, 2),
                ('sweet potatoes', 11, 12),
                ('tomatoes', 1, 12),
                ('zucchini', 8, 2)) AS k (key, first, last)
            WHERE p.key = k.key AND p.sow_from = k.first AND p.sow_to = k.last;
            """);

        // The months two sources agree on where it's warm temperate (3). A plant's own stay as they are until someone asks for these.
        migrationBuilder.Sql("""
            INSERT INTO potager.plant_months (plant_key, climate, sow_from, sow_to, source, note) VALUES
                ('basil', 3, 9, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('beans', 3, 9, 1, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('beetroot', 3, 7, 3, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('broccoli', 3, 2, 4, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('capsicums', 3, 8, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('carrots', 3, 10, 3, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('coriander', 3, 8, 11, 'The Seed Collection and Green Adelaide, warm temperate Australia', 'It can be sown in March and April too.'),
                ('cucumbers', 3, 9, 1, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('garlic', 3, 3, 5, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('lettuce', 3, 1, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('mint', 3, 9, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('parsley', 3, 8, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('potatoes', 3, 8, 11, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('pumpkins', 3, 9, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('radishes', 3, 1, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('silverbeet', 3, 9, 3, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('snow peas', 3, 4, 9, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('strawberries', 3, 6, 7, 'The Seed Collection and Diggers, warm temperate Australia', ''),
                ('sweet corn', 3, 11, 1, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('sweet potatoes', 3, 9, 11, 'The Seed Collection and Sustainable Gardening Australia, warm temperate Australia', ''),
                ('tomatoes', 3, 8, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', ''),
                ('zucchini', 3, 9, 12, 'The Seed Collection and Green Adelaide, warm temperate Australia', '');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "frost_nights",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "plant_months",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "sow_notices",
            schema: "potager");

        migrationBuilder.DropIndex(
            name: "IX_plants_key",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plants_frost",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plants_months_for",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plants_sowing",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "frost",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "key",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "min_soil_c",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "months_for",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "sow_every_days",
            schema: "potager",
            table: "plants");
    }
}
