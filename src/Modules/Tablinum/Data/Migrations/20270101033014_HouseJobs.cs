using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <inheritdoc />
public partial class _20270101033014_HouseJobs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_jobs_schedule",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.AlterColumn<Guid>(
            name: "thing_id",
            schema: "tablinum",
            table: "work",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<string>(
            name: "place",
            schema: "tablinum",
            table: "work",
            type: "character varying(60)",
            maxLength: 60,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<int>(
            name: "rooms_checked",
            schema: "tablinum",
            table: "work",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<List<string>>(
            name: "rooms_left",
            schema: "tablinum",
            table: "work",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'::text[]");

        migrationBuilder.AlterColumn<Guid>(
            name: "thing_id",
            schema: "tablinum",
            table: "papers",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<Guid>(
            name: "work_id",
            schema: "tablinum",
            table: "papers",
            type: "uuid",
            nullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "thing_id",
            schema: "tablinum",
            table: "jobs",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AlterColumn<DateOnly>(
            name: "next_due",
            schema: "tablinum",
            table: "jobs",
            type: "date",
            nullable: true,
            oldClrType: typeof(DateOnly),
            oldType: "date");

        migrationBuilder.AddColumn<bool>(
            name: "for_battery",
            schema: "tablinum",
            table: "jobs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "once",
            schema: "tablinum",
            table: "jobs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "place",
            schema: "tablinum",
            table: "jobs",
            type: "character varying(60)",
            maxLength: 60,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<Guid>(
            name: "room_id",
            schema: "tablinum",
            table: "jobs",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "when_needed",
            schema: "tablinum",
            table: "jobs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "bookings",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_id = table.Column<Guid>(type: "uuid", nullable: true),
                on = table.Column<DateOnly>(type: "date", nullable: false),
                from = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                until = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                trade_id = table.Column<Guid>(type: "uuid", nullable: true),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                cost_cents = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bookings", x => x.id);
                table.CheckConstraint("ck_bookings_times", "until IS NULL OR (\"from\" IS NOT NULL AND until >= \"from\")");
                table.ForeignKey(
                    name: "FK_bookings_jobs_job_id",
                    column: x => x.job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_bookings_trades_trade_id",
                    column: x => x.trade_id,
                    principalSchema: "tablinum",
                    principalTable: "trades",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_bookings_work_work_id",
                    column: x => x.work_id,
                    principalSchema: "tablinum",
                    principalTable: "work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "job_things",
            schema: "tablinum",
            columns: table => new
            {
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_job_things", x => new { x.job_id, x.thing_id });
                table.ForeignKey(
                    name: "FK_job_things_jobs_job_id",
                    column: x => x.job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_job_things_things_thing_id",
                    column: x => x.thing_id,
                    principalSchema: "tablinum",
                    principalTable: "things",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "rooms",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                battery_id = table.Column<Guid>(type: "uuid", nullable: true),
                battery_count = table.Column<int>(type: "integer", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rooms", x => x.id);
                table.CheckConstraint("ck_rooms_battery_count", "battery_count >= 0");
                table.ForeignKey(
                    name: "FK_rooms_consumables_battery_id",
                    column: x => x.battery_id,
                    principalSchema: "tablinum",
                    principalTable: "consumables",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_rooms_things_thing_id",
                    column: x => x.thing_id,
                    principalSchema: "tablinum",
                    principalTable: "things",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "room_checks",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                room_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_id = table.Column<Guid>(type: "uuid", nullable: true),
                result = table.Column<short>(type: "smallint", nullable: false),
                note = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                made_job_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_room_checks", x => x.id);
                table.ForeignKey(
                    name: "FK_room_checks_jobs_job_id",
                    column: x => x.job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_room_checks_jobs_made_job_id",
                    column: x => x.made_job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_room_checks_rooms_room_id",
                    column: x => x.room_id,
                    principalSchema: "tablinum",
                    principalTable: "rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_room_checks_work_work_id",
                    column: x => x.work_id,
                    principalSchema: "tablinum",
                    principalTable: "work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "battery_changes",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                room_id = table.Column<Guid>(type: "uuid", nullable: false),
                on = table.Column<DateOnly>(type: "date", nullable: false),
                work_id = table.Column<Guid>(type: "uuid", nullable: true),
                check_id = table.Column<Guid>(type: "uuid", nullable: true),
                consumable_id = table.Column<Guid>(type: "uuid", nullable: true),
                took = table.Column<int>(type: "integer", nullable: false),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_battery_changes", x => x.id);
                table.ForeignKey(
                    name: "FK_battery_changes_consumables_consumable_id",
                    column: x => x.consumable_id,
                    principalSchema: "tablinum",
                    principalTable: "consumables",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_battery_changes_room_checks_check_id",
                    column: x => x.check_id,
                    principalSchema: "tablinum",
                    principalTable: "room_checks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_battery_changes_rooms_room_id",
                    column: x => x.room_id,
                    principalSchema: "tablinum",
                    principalTable: "rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_battery_changes_work_work_id",
                    column: x => x.work_id,
                    principalSchema: "tablinum",
                    principalTable: "work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_papers_work_id",
            schema: "tablinum",
            table: "papers",
            column: "work_id");

        migrationBuilder.CreateIndex(
            name: "IX_jobs_room_id",
            schema: "tablinum",
            table: "jobs",
            column: "room_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_jobs_schedule",
            schema: "tablinum",
            table: "jobs",
            sql: "(every_weeks IS NOT NULL)::int + (every_months IS NOT NULL)::int + (year_month IS NOT NULL AND year_day IS NOT NULL)::int + once::int + when_needed::int = 1");

        migrationBuilder.CreateIndex(
            name: "IX_battery_changes_check_id",
            schema: "tablinum",
            table: "battery_changes",
            column: "check_id");

        migrationBuilder.CreateIndex(
            name: "IX_battery_changes_consumable_id",
            schema: "tablinum",
            table: "battery_changes",
            column: "consumable_id");

        migrationBuilder.CreateIndex(
            name: "IX_battery_changes_room_id",
            schema: "tablinum",
            table: "battery_changes",
            column: "room_id");

        migrationBuilder.CreateIndex(
            name: "IX_battery_changes_work_id",
            schema: "tablinum",
            table: "battery_changes",
            column: "work_id");

        migrationBuilder.CreateIndex(
            name: "IX_bookings_job_id",
            schema: "tablinum",
            table: "bookings",
            column: "job_id");

        migrationBuilder.CreateIndex(
            name: "IX_bookings_trade_id",
            schema: "tablinum",
            table: "bookings",
            column: "trade_id");

        migrationBuilder.CreateIndex(
            name: "IX_bookings_work_id",
            schema: "tablinum",
            table: "bookings",
            column: "work_id");

        migrationBuilder.CreateIndex(
            name: "IX_job_things_thing_id",
            schema: "tablinum",
            table: "job_things",
            column: "thing_id");

        migrationBuilder.CreateIndex(
            name: "IX_room_checks_job_id",
            schema: "tablinum",
            table: "room_checks",
            column: "job_id");

        migrationBuilder.CreateIndex(
            name: "IX_room_checks_made_job_id",
            schema: "tablinum",
            table: "room_checks",
            column: "made_job_id");

        migrationBuilder.CreateIndex(
            name: "IX_room_checks_room_id",
            schema: "tablinum",
            table: "room_checks",
            column: "room_id");

        migrationBuilder.CreateIndex(
            name: "IX_room_checks_work_id",
            schema: "tablinum",
            table: "room_checks",
            column: "work_id");

        migrationBuilder.CreateIndex(
            name: "IX_rooms_battery_id",
            schema: "tablinum",
            table: "rooms",
            column: "battery_id");

        migrationBuilder.CreateIndex(
            name: "IX_rooms_thing_id",
            schema: "tablinum",
            table: "rooms",
            column: "thing_id");

        migrationBuilder.AddForeignKey(
            name: "FK_jobs_rooms_room_id",
            schema: "tablinum",
            table: "jobs",
            column: "room_id",
            principalSchema: "tablinum",
            principalTable: "rooms",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_papers_work_work_id",
            schema: "tablinum",
            table: "papers",
            column: "work_id",
            principalSchema: "tablinum",
            principalTable: "work",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_jobs_rooms_room_id",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropForeignKey(
            name: "FK_papers_work_work_id",
            schema: "tablinum",
            table: "papers");

        migrationBuilder.DropTable(
            name: "battery_changes",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "bookings",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "job_things",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "room_checks",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "rooms",
            schema: "tablinum");

        migrationBuilder.DropIndex(
            name: "IX_papers_work_id",
            schema: "tablinum",
            table: "papers");

        migrationBuilder.DropIndex(
            name: "IX_jobs_room_id",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropCheckConstraint(
            name: "ck_jobs_schedule",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "place",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropColumn(
            name: "rooms_checked",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropColumn(
            name: "rooms_left",
            schema: "tablinum",
            table: "work");

        migrationBuilder.DropColumn(
            name: "work_id",
            schema: "tablinum",
            table: "papers");

        migrationBuilder.DropColumn(
            name: "for_battery",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "once",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "place",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "room_id",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "when_needed",
            schema: "tablinum",
            table: "jobs");

        migrationBuilder.AlterColumn<Guid>(
            name: "thing_id",
            schema: "tablinum",
            table: "work",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "thing_id",
            schema: "tablinum",
            table: "papers",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "thing_id",
            schema: "tablinum",
            table: "jobs",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AlterColumn<DateOnly>(
            name: "next_due",
            schema: "tablinum",
            table: "jobs",
            type: "date",
            nullable: false,
            defaultValue: new DateOnly(1, 1, 1),
            oldClrType: typeof(DateOnly),
            oldType: "date",
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_jobs_schedule",
            schema: "tablinum",
            table: "jobs",
            sql: "(every_weeks IS NOT NULL)::int + (every_months IS NOT NULL)::int + (year_month IS NOT NULL AND year_day IS NOT NULL)::int = 1");
    }
}
