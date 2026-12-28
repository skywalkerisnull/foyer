using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261228191622_WeekStartsOn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "week_change_meals",
            columns: table => new
            {
                entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                before = table.Column<DateOnly>(type: "date", nullable: false),
                given = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_week_change_meals", x => x.entry_id);
                table.ForeignKey(
                    name: "FK_week_change_meals_meal_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "week_changes",
            columns: table => new
            {
                number = table.Column<int>(type: "integer", nullable: false),
                starts = table.Column<short>(type: "smallint", nullable: false),
                was = table.Column<short>(type: "smallint", nullable: false),
                put_back = table.Column<bool>(type: "boolean", nullable: false),
                changed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_week_changes", x => x.number);
                table.CheckConstraint("ck_week_changes_days", "starts BETWEEN 0 AND 6 AND was BETWEEN 0 AND 6 AND starts <> was");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "week_change_meals");

        migrationBuilder.DropTable(
            name: "week_changes");
    }
}
