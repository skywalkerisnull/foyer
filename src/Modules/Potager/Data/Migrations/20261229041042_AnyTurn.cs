using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261229041042_AnyTurn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_placed",
            schema: "potager",
            table: "beds");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_placed",
            schema: "potager",
            table: "beds",
            sql: "num_nulls(area_id, x_cm, y_cm, turn_deg) IN (0, 4) AND (x_cm IS NULL OR width_cm IS NOT NULL) AND turn_deg BETWEEN 0 AND 359");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_beds_placed",
            schema: "potager",
            table: "beds");

        migrationBuilder.AddCheckConstraint(
            name: "ck_beds_placed",
            schema: "potager",
            table: "beds",
            sql: "num_nulls(area_id, x_cm, y_cm, turn_deg) IN (0, 4) AND (x_cm IS NULL OR width_cm IS NOT NULL) AND turn_deg BETWEEN 0 AND 345 AND turn_deg % 15 = 0");
    }
}
