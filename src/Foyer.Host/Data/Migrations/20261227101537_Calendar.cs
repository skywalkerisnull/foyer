using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227101537_Calendar : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "calendars",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_id = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                is_main = table.Column<bool>(type: "boolean", nullable: false),
                sharing = table.Column<short>(type: "smallint", nullable: false),
                is_listed = table.Column<bool>(type: "boolean", nullable: false),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_calendars", x => x.id);
                table.CheckConstraint("ck_calendars_sharing", "sharing BETWEEN 1 AND 3");
                table.ForeignKey(
                    name: "FK_calendars_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "calendar_events",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                calendar_id = table.Column<Guid>(type: "uuid", nullable: false),
                starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                all_day = table.Column<bool>(type: "boolean", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                place = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_calendar_events", x => x.id);
                table.ForeignKey(
                    name: "FK_calendar_events_calendars_calendar_id",
                    column: x => x.calendar_id,
                    principalSchema: "home",
                    principalTable: "calendars",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_calendar_events_calendar_id",
            schema: "home",
            table: "calendar_events",
            column: "calendar_id");

        migrationBuilder.CreateIndex(
            name: "IX_calendar_events_starts_at",
            schema: "home",
            table: "calendar_events",
            column: "starts_at");

        migrationBuilder.CreateIndex(
            name: "IX_calendars_person_id_source_id",
            schema: "home",
            table: "calendars",
            columns: new[] { "person_id", "source_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "calendar_events",
            schema: "home");

        migrationBuilder.DropTable(
            name: "calendars",
            schema: "home");
    }
}
