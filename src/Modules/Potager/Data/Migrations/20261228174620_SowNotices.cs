using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228174620_SowNotices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "frost_nights",
            schema: "potager",
            columns: table => new
            {
                night = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_frost_nights", x => x.night);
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
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "frost_nights",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "sow_notices",
            schema: "potager");
    }
}
