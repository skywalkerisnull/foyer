using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228070603_Families : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "family",
            schema: "potager",
            table: "plants",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddCheckConstraint(
            name: "ck_plants_family",
            schema: "potager",
            table: "plants",
            sql: "family BETWEEN 0 AND 13");

        // The starting plants', but not of one that's been renamed, perhaps to something else. from here on they're the family's.
        migrationBuilder.Sql("""
            UPDATE potager.plants p SET family = k.family FROM (VALUES
                ('018f0000-0000-7000-8000-000000000001'::uuid, 'basil', 9),
                ('018f0000-0000-7000-8000-000000000002'::uuid, 'beans', 3),
                ('018f0000-0000-7000-8000-000000000003'::uuid, 'beetroot', 6),
                ('018f0000-0000-7000-8000-000000000004'::uuid, 'broccoli', 2),
                ('018f0000-0000-7000-8000-000000000005'::uuid, 'capsicums', 1),
                ('018f0000-0000-7000-8000-000000000006'::uuid, 'carrots', 5),
                ('018f0000-0000-7000-8000-000000000007'::uuid, 'coriander', 5),
                ('018f0000-0000-7000-8000-000000000008'::uuid, 'cucumbers', 7),
                ('018f0000-0000-7000-8000-000000000009'::uuid, 'garlic', 4),
                ('018f0000-0000-7000-8000-000000000010'::uuid, 'lettuce', 8),
                ('018f0000-0000-7000-8000-000000000011'::uuid, 'mint', 9),
                ('018f0000-0000-7000-8000-000000000012'::uuid, 'parsley', 5),
                ('018f0000-0000-7000-8000-000000000013'::uuid, 'potatoes', 1),
                ('018f0000-0000-7000-8000-000000000014'::uuid, 'pumpkins', 7),
                ('018f0000-0000-7000-8000-000000000015'::uuid, 'radishes', 2),
                ('018f0000-0000-7000-8000-000000000016'::uuid, 'silverbeet', 6),
                ('018f0000-0000-7000-8000-000000000017'::uuid, 'snow peas', 3),
                ('018f0000-0000-7000-8000-000000000018'::uuid, 'strawberries', 11),
                ('018f0000-0000-7000-8000-000000000019'::uuid, 'sweet corn', 10),
                ('018f0000-0000-7000-8000-000000000020'::uuid, 'sweet potatoes', 12),
                ('018f0000-0000-7000-8000-000000000021'::uuid, 'tomatoes', 1),
                ('018f0000-0000-7000-8000-000000000022'::uuid, 'zucchini', 7)) AS k (id, name_key, family)
            WHERE p.id = k.id AND p.name_key = k.name_key;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_plants_family",
            schema: "potager",
            table: "plants");

        migrationBuilder.DropColumn(
            name: "family",
            schema: "potager",
            table: "plants");
    }
}
