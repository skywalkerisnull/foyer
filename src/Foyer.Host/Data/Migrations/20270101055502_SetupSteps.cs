using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270101055502_SetupSteps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "setup_steps",
            schema: "home",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                state = table.Column<short>(type: "smallint", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_setup_steps", x => x.id);
                table.CheckConstraint("ck_setup_steps_state", "state IN (1, 2)");
                table.ForeignKey(
                    name: "FK_setup_steps_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_setup_steps_person_id",
            schema: "home",
            table: "setup_steps",
            column: "person_id");

        // A home already in use has been using its apps and has its people, so setup doesn't ask it those, nor where it is if it has said. A new one has nobody yet. "home.before" is kept so Home only ever mentions setup to it in a line.
        migrationBuilder.Sql("INSERT INTO home.setup_steps (id, state, at) SELECT said.id, 1, now() FROM (VALUES ('home.before'), ('home.apps'), ('home.people')) AS said (id) WHERE EXISTS (SELECT 1 FROM home.people)");
        migrationBuilder.Sql("INSERT INTO home.setup_steps (id, state, at) SELECT 'home.place', 1, now() WHERE EXISTS (SELECT 1 FROM home.people) AND EXISTS (SELECT 1 FROM home.weather_place)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "setup_steps",
            schema: "home");
    }
}
