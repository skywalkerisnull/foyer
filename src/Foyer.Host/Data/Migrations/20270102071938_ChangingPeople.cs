using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270102071938_ChangingPeople : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "changing_people",
            schema: "home",
            columns: table => new
            {
                household_id = table.Column<Guid>(type: "uuid", nullable: false),
                holder = table.Column<Guid>(type: "uuid", nullable: true),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_changing_people", x => x.household_id);
                table.ForeignKey(
                    name: "FK_changing_people_households_household_id",
                    column: x => x.household_id,
                    principalSchema: "home",
                    principalTable: "households",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "changing_people",
            schema: "home");
    }
}
