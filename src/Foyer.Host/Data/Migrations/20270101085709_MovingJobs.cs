using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270101085709_MovingJobs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "moving_jobs",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                days_from = table.Column<short>(type: "smallint", nullable: true),
                day = table.Column<DateOnly>(type: "date", nullable: true),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                added_by = table.Column<Guid>(type: "uuid", nullable: true),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                done_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_moving_jobs", x => x.id);
                table.CheckConstraint("ck_moving_jobs_kind", "kind BETWEEN 1 AND 2");
                table.ForeignKey(
                    name: "FK_moving_jobs_moves_move_id",
                    column: x => x.move_id,
                    principalSchema: "home",
                    principalTable: "moves",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_moving_jobs_people_added_by",
                    column: x => x.added_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_moving_jobs_people_done_by",
                    column: x => x.done_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_moving_jobs_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_moving_jobs_added_by",
            schema: "home",
            table: "moving_jobs",
            column: "added_by");

        migrationBuilder.CreateIndex(
            name: "IX_moving_jobs_done_by",
            schema: "home",
            table: "moving_jobs",
            column: "done_by");

        migrationBuilder.CreateIndex(
            name: "IX_moving_jobs_move_id_key",
            schema: "home",
            table: "moving_jobs",
            columns: new[] { "move_id", "key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_moving_jobs_person_id",
            schema: "home",
            table: "moving_jobs",
            column: "person_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "moving_jobs",
            schema: "home");
    }
}
