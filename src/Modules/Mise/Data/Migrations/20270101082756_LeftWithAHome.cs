using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101082756_LeftWithAHome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_takeaway_places_name_key",
            table: "takeaway_places");

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            table: "takeaway_places",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "moved",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_moved", x => x.move_id);
            });

        migrationBuilder.CreateTable(
            name: "moving_answers",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false),
                way = table.Column<short>(type: "smallint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_moving_answers", x => new { x.move_id, x.thing_id });
                table.CheckConstraint("ck_moving_answers_way", "way BETWEEN 1 AND 3");
            });

        migrationBuilder.CreateIndex(
            name: "IX_takeaway_places_name_key",
            table: "takeaway_places",
            column: "name_key",
            unique: true,
            filter: "left_with IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "moved");

        migrationBuilder.DropTable(
            name: "moving_answers");

        migrationBuilder.DropIndex(
            name: "IX_takeaway_places_name_key",
            table: "takeaway_places");

        migrationBuilder.DropColumn(
            name: "left_with",
            table: "takeaway_places");

        migrationBuilder.CreateIndex(
            name: "IX_takeaway_places_name_key",
            table: "takeaway_places",
            column: "name_key",
            unique: true);
    }
}
