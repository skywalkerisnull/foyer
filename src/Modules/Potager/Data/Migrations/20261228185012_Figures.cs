using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228185012_Figures : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "old_days",
            schema: "potager",
            table: "plants",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "old_spacing",
            schema: "potager",
            table: "plants",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Room for the months' source and the other figures' beside the family's own words.
        migrationBuilder.AlterColumn<string>(
            name: "source",
            schema: "potager",
            table: "plants",
            type: "character varying(400)",
            maxLength: 400,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(200)",
            oldMaxLength: 200);

        migrationBuilder.CreateTable(
            name: "plant_figures",
            schema: "potager",
            columns: table => new
            {
                plant_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                days_from = table.Column<short>(type: "smallint", nullable: true),
                days_to = table.Column<short>(type: "smallint", nullable: true),
                spacing_from_cm = table.Column<short>(type: "smallint", nullable: true),
                spacing_to_cm = table.Column<short>(type: "smallint", nullable: true),
                source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plant_figures", x => x.plant_key);
                table.CheckConstraint("ck_plant_figures", "days_from > 0 AND days_to >= days_from AND spacing_from_cm > 0 AND spacing_to_cm >= spacing_from_cm");
            });

        // Null is where there's none.
        migrationBuilder.Sql("""
            INSERT INTO potager.plant_figures (plant_key, days_from, days_to, spacing_from_cm, spacing_to_cm, source) VALUES
                ('basil', NULL, NULL, 30, NULL, 'Virginia Cooperative Extension'),
                ('beans', 60, 90, 15, 30, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('beetroot', 60, 90, 5, 10, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('broccoli', 60, 90, 30, 45, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('capsicums', 90, 120, 30, 38, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('carrots', 60, 90, 5, 8, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('coriander', NULL, NULL, 45, NULL, 'Virginia Cooperative Extension'),
                ('cucumbers', 60, 90, 30, 45, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('garlic', NULL, NULL, 8, 10, 'Virginia Cooperative Extension'),
                ('lettuce', 56, NULL, 25, 30, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('mint', NULL, NULL, 45, NULL, 'Virginia Cooperative Extension'),
                ('parsley', 70, 84, 15, NULL, 'Virginia Cooperative Extension'),
                ('potatoes', 90, 120, 25, 30, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('pumpkins', 90, 120, 60, 90, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('radishes', 42, NULL, 10, NULL, 'Health and Wellbeing Queensland'),
                ('silverbeet', 60, 90, 15, 23, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('snow peas', NULL, NULL, 5, 10, 'Virginia Cooperative Extension'),
                ('strawberries', NULL, NULL, 30, NULL, 'Virginia Cooperative Extension'),
                ('sweet corn', 90, 120, 38, 46, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('sweet potatoes', 180, NULL, 23, 30, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('tomatoes', 60, 90, 45, 60, 'Health and Wellbeing Queensland and Virginia Cooperative Extension'),
                ('zucchini', 60, 90, 45, 60, 'Health and Wellbeing Queensland and Virginia Cooperative Extension');
            INSERT INTO potager.plant_months (plant_key, climate, sow_from, sow_to, source, note) VALUES
                ('basil', 2, 8, 2, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('lettuce', 2, 1, 12, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('parsley', 2, 3, 5, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('radishes', 2, 1, 12, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('silverbeet', 2, 1, 12, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('sweet potatoes', 2, 11, 12, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('tomatoes', 2, 1, 12, 'Health and Wellbeing Queensland, school veggie gardens factsheet', ''),
                ('capsicums', 2, 10, 12, 'Health and Wellbeing Queensland, planting chart', 'Its months are from a chart of October to December, so others may do too.'),
                ('cucumbers', 2, 10, 12, 'Health and Wellbeing Queensland, planting chart', 'Its months are from a chart of October to December, so others may do too.'),
                ('pumpkins', 2, 10, 12, 'Health and Wellbeing Queensland, planting chart', 'Its months are from a chart of October to December, so others may do too.'),
                ('sweet corn', 2, 10, 11, 'Health and Wellbeing Queensland, planting chart', 'Its months are from a chart of October to December, so others may do too.'),
                ('zucchini', 2, 10, 12, 'Health and Wellbeing Queensland, planting chart', 'Its months are from a chart of October to December, so others may do too.');
            """);

        // The figures they came with, here to know them by and advice to nobody: whoever still has them is offered the new ones.
        migrationBuilder.Sql("""
            UPDATE potager.plants p SET old_days = (p.days_from, p.days_to) IS NOT DISTINCT FROM (k.d1, k.d2), old_spacing = (p.spacing_from_cm, p.spacing_to_cm) IS NOT DISTINCT FROM (k.s1, k.s2) FROM (VALUES
                ('basil', 60, 90::int, 20, 25::int),
                ('beans', 60, 90::int, 10, 20::int),
                ('beetroot', 60, NULL::int, 20, 30::int),
                ('broccoli', 60, 120::int, 35, 50::int),
                ('capsicums', 60, 90::int, 20, 50::int),
                ('carrots', 90, 120::int, 5, 30::int),
                ('coriander', 60, NULL::int, 45, NULL::int),
                ('cucumbers', 60, NULL::int, 40, 60::int),
                ('garlic', 120, 180::int, 10, 12::int),
                ('lettuce', 56, NULL::int, 20, 30::int),
                ('mint', 60, 90::int, 30, NULL::int),
                ('parsley', 60, 150::int, 20, 30::int),
                ('potatoes', 120, 150::int, 30, 40::int),
                ('pumpkins', 120, 150::int, 90, 120::int),
                ('radishes', 42, NULL::int, 10, NULL::int),
                ('silverbeet', 60, 90::int, 15, 30::int),
                ('snow peas', 90, NULL::int, 8, 10::int),
                ('strawberries', 90, NULL::int, 30, 100::int),
                ('sweet corn', 90, NULL::int, 20, 30::int),
                ('sweet potatoes', 180, NULL::int, 40, 60::int),
                ('tomatoes', 90, 120::int, 40, 60::int),
                ('zucchini', 60, NULL::int, 50, 90::int)) AS k (key, d1, d2, s1, s2)
            WHERE p.key = k.key;
            """);

        // A garden nobody has begun starts with the new ones, and with no months where there's no source for them.
        migrationBuilder.Sql("""
            CREATE TEMP TABLE begun ON COMMIT DROP AS SELECT 1 WHERE EXISTS (SELECT 1 FROM potager.beds) OR EXISTS (SELECT 1 FROM potager.plantings) OR EXISTS (SELECT 1 FROM potager.harvests) OR EXISTS (SELECT 1 FROM potager.seed_packets) OR EXISTS (SELECT 1 FROM potager.plants WHERE chosen);
            UPDATE potager.plants p SET days_from = f.days_from, days_to = f.days_to, old_days = false FROM potager.plant_figures f WHERE f.plant_key = p.key AND p.old_days AND NOT EXISTS (SELECT 1 FROM begun);
            UPDATE potager.plants p SET spacing_from_cm = f.spacing_from_cm, spacing_to_cm = f.spacing_to_cm, old_spacing = false FROM potager.plant_figures f WHERE f.plant_key = p.key AND p.old_spacing AND NOT EXISTS (SELECT 1 FROM begun);
            UPDATE potager.plants p SET sow_from = NULL, sow_to = NULL, note = btrim(regexp_replace(p.note, '(Seedlings can go in until|It can be sown again in) [A-Z][a-z]+\.', '', 'g')) WHERE p.months_for = 2 AND NOT EXISTS (SELECT 1 FROM begun);
            UPDATE potager.plants p SET sow_from = m.sow_from, sow_to = m.sow_to, note = btrim(p.note || ' ' || m.note) FROM potager.plant_months m WHERE m.plant_key = p.key AND m.climate = 2 AND p.months_for = 2 AND NOT EXISTS (SELECT 1 FROM begun);
            UPDATE potager.plants p SET source = coalesce('Months: ' || (SELECT m.source FROM potager.plant_months m WHERE m.plant_key = p.key AND m.climate = p.months_for) || '. Other figures: ', '') || f.source
                FROM potager.plant_figures f WHERE f.plant_key = p.key AND p.source LIKE '%Gardenate, sub-tropical Australia' AND NOT EXISTS (SELECT 1 FROM begun);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "plant_figures",
            schema: "potager");

        migrationBuilder.Sql("ALTER TABLE potager.plants ALTER COLUMN source TYPE character varying(200) USING left(source, 200);");

        migrationBuilder.DropColumn(
            name: "old_days",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "old_spacing",
            schema: "potager",
            table: "plants");
    }
}
