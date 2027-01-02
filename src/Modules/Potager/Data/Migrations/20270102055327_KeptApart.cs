using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <summary>Step 6 of keeping homes apart (ADR-0028), for the garden's tables: the home in each, and foreign keys with it beside the old. The old go in step 14.</summary>
public partial class _20270102055327_KeptApart : Migration
{
    internal static readonly string[] Tables =
    [
        "areas", "beds", "beds_before_move", "chore_records", "chores", "fill_notices", "fills", "frost_nights", "grounds", "harvests", "job_ticks", "map_moves", "months_before_move",
        "moved", "moving_answers", "planting_moves", "plantings", "plantings_before_move", "plants", "seed_packets", "sow_notices", "spray_beds", "spray_grounds", "spray_plantings",
        "spray_products", "spray_waits", "sprays", "supports",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddTheHome(PotagerDbContext.Schema, Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeTheHomeAway(PotagerDbContext.Schema, Tables);
}
