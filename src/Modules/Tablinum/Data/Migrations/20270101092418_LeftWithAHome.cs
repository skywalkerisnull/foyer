using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <inheritdoc />
public partial class _20270101092418_LeftWithAHome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "work",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "trades",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "things",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "rooms",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "papers",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "jobs",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "left_day",
            schema: "tablinum",
            table: "bins",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "left_with",
            schema: "tablinum",
            table: "bins",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "moved",
            schema: "tablinum",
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
            schema: "tablinum",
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

        migrationBuilder.CreateTable(
            name: "rounds_before_move",
            schema: "tablinum",
            columns: table => new
            {
                move_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rounds_before_move", x => new { x.move_id, x.job_id });
                table.ForeignKey(
                    name: "FK_rounds_before_move_jobs_job_id",
                    column: x => x.job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_rounds_before_move_things_thing_id",
                    column: x => x.thing_id,
                    principalSchema: "tablinum",
                    principalTable: "things",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_work_left_with",
            schema: "tablinum",
            table: "work",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_trades_left_with",
            schema: "tablinum",
            table: "trades",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_things_left_with",
            schema: "tablinum",
            table: "things",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_rooms_left_with",
            schema: "tablinum",
            table: "rooms",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_papers_left_with",
            schema: "tablinum",
            table: "papers",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_jobs_left_with",
            schema: "tablinum",
            table: "jobs",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_bins_left_with",
            schema: "tablinum",
            table: "bins",
            column: "left_with");

        migrationBuilder.CreateIndex(
            name: "IX_rounds_before_move_job_id",
            schema: "tablinum",
            table: "rounds_before_move",
            column: "job_id");

        migrationBuilder.CreateIndex(
            name: "IX_rounds_before_move_thing_id",
            schema: "tablinum",
            table: "rounds_before_move",
            column: "thing_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "moved",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "moving_answers",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "rounds_before_move",
            schema: "tablinum");

        migrationBuilder.DropIndex(
            name: "IX_work_left_with",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropIndex(
            name: "IX_trades_left_with",
            schema: "tablinum",
            table: "trades");

        migrationBuilder.DropIndex(
            name: "IX_things_left_with",
            schema: "tablinum",
            table: "things");

        migrationBuilder.DropIndex(
            name: "IX_rooms_left_with",
            schema: "tablinum",
            table: "rooms");

        migrationBuilder.DropIndex(
            name: "IX_papers_left_with",
            schema: "tablinum",
            table: "papers");

        migrationBuilder.DropIndex(
            name: "IX_jobs_left_with",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropIndex(
            name: "IX_bins_left_with",
            schema: "tablinum",
            table: "bins");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "trades");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "things");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "rooms");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "papers");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "left_day",
            schema: "tablinum",
            table: "bins");

        migrationBuilder.DropColumn(
            name: "left_with",
            schema: "tablinum",
            table: "bins");
    }
}
