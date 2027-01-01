using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270101062659_SetupOwnSteps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "setup_own_steps",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_setup_own_steps", x => new { x.person_id, x.id });
                table.ForeignKey(
                    name: "FK_setup_own_steps_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "setup_own_steps",
            schema: "home");
    }
}
