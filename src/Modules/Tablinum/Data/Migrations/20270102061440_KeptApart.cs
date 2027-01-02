using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <summary>Step 6 of keeping homes apart (ADR-0028), for the house's tables: the home in each, and foreign keys with it beside the old. The old go in step 14.</summary>
public partial class _20270102061440_KeptApart : Migration
{
    internal static readonly string[] Tables =
    [
        "battery_changes", "bin_changes", "bin_holidays", "bin_turns", "bins", "bins_out", "bookings", "consumables", "job_things", "job_uses", "jobs", "moved", "moving_answers",
        "paper_files", "papers", "purchases", "room_checks", "rooms", "rounds_before_move", "things", "trades", "work", "work_uses",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddTheHome(TablinumModule.Id, Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeTheHomeAway(TablinumModule.Id, Tables);
}
