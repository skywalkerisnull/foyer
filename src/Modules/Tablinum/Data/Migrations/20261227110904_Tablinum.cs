using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <inheritdoc />
public partial class _20261227110904_Tablinum : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "tablinum");

        migrationBuilder.CreateTable(
            name: "consumables",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                size = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                name_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                remaining = table.Column<int>(type: "integer", nullable: false),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_consumables", x => x.id);
                table.CheckConstraint("ck_consumables_remaining", "remaining >= 0");
            });

        migrationBuilder.CreateTable(
            name: "things",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                place = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                make = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                model = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                serial = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                bought_on = table.Column<DateOnly>(type: "date", nullable: true),
                bought_from = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                warranty_until = table.Column<DateOnly>(type: "date", nullable: true),
                notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_things", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "trades",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                does = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_trades", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "purchases",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                consumable_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_purchases", x => x.id);
                table.ForeignKey(
                    name: "FK_purchases_consumables_consumable_id",
                    column: x => x.consumable_id,
                    principalSchema: "tablinum",
                    principalTable: "consumables",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "jobs",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                every_weeks = table.Column<int>(type: "integer", nullable: true),
                every_months = table.Column<int>(type: "integer", nullable: true),
                year_month = table.Column<short>(type: "smallint", nullable: true),
                year_day = table.Column<short>(type: "smallint", nullable: true),
                steps = table.Column<List<string>>(type: "text[]", nullable: false),
                minutes = table.Column<int>(type: "integer", nullable: false),
                tools = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                manual_page = table.Column<int>(type: "integer", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                next_due = table.Column<DateOnly>(type: "date", nullable: false),
                last_done = table.Column<DateOnly>(type: "date", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                round = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_jobs", x => x.id);
                table.CheckConstraint("ck_jobs_schedule", "(every_weeks IS NOT NULL)::int + (every_months IS NOT NULL)::int + (year_month IS NOT NULL AND year_day IS NOT NULL)::int = 1");
                table.ForeignKey(
                    name: "FK_jobs_things_thing_id",
                    column: x => x.thing_id,
                    principalSchema: "tablinum",
                    principalTable: "things",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "papers",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                content_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_papers", x => x.id);
                table.ForeignKey(
                    name: "FK_papers_things_thing_id",
                    column: x => x.thing_id,
                    principalSchema: "tablinum",
                    principalTable: "things",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "job_uses",
            schema: "tablinum",
            columns: table => new
            {
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                consumable_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_job_uses", x => new { x.job_id, x.consumable_id });
                table.CheckConstraint("ck_job_uses_amount", "amount > 0");
                table.ForeignKey(
                    name: "FK_job_uses_consumables_consumable_id",
                    column: x => x.consumable_id,
                    principalSchema: "tablinum",
                    principalTable: "consumables",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_job_uses_jobs_job_id",
                    column: x => x.job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                thing_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: true),
                what = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                done_on = table.Column<DateOnly>(type: "date", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                person_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                trade_id = table.Column<Guid>(type: "uuid", nullable: true),
                trade_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                cost_cents = table.Column<int>(type: "integer", nullable: false),
                recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                due_before = table.Column<DateOnly>(type: "date", nullable: true),
                done_before = table.Column<DateOnly>(type: "date", nullable: true),
                due_after = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_work", x => x.id);
                table.CheckConstraint("ck_work_cost", "cost_cents >= 0");
                table.ForeignKey(
                    name: "FK_work_jobs_job_id",
                    column: x => x.job_id,
                    principalSchema: "tablinum",
                    principalTable: "jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_work_things_thing_id",
                    column: x => x.thing_id,
                    principalSchema: "tablinum",
                    principalTable: "things",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_work_trades_trade_id",
                    column: x => x.trade_id,
                    principalSchema: "tablinum",
                    principalTable: "trades",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "paper_files",
            schema: "tablinum",
            columns: table => new
            {
                paper_id = table.Column<Guid>(type: "uuid", nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_paper_files", x => x.paper_id);
                table.ForeignKey(
                    name: "FK_paper_files_papers_paper_id",
                    column: x => x.paper_id,
                    principalSchema: "tablinum",
                    principalTable: "papers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_uses",
            schema: "tablinum",
            columns: table => new
            {
                work_id = table.Column<Guid>(type: "uuid", nullable: false),
                consumable_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_work_uses", x => new { x.work_id, x.consumable_id });
                table.ForeignKey(
                    name: "FK_work_uses_consumables_consumable_id",
                    column: x => x.consumable_id,
                    principalSchema: "tablinum",
                    principalTable: "consumables",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_work_uses_work_work_id",
                    column: x => x.work_id,
                    principalSchema: "tablinum",
                    principalTable: "work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_consumables_name_key",
            schema: "tablinum",
            table: "consumables",
            column: "name_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_job_uses_consumable_id",
            schema: "tablinum",
            table: "job_uses",
            column: "consumable_id");

        migrationBuilder.CreateIndex(
            name: "IX_jobs_next_due",
            schema: "tablinum",
            table: "jobs",
            column: "next_due");

        migrationBuilder.CreateIndex(
            name: "IX_jobs_person_id",
            schema: "tablinum",
            table: "jobs",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_jobs_thing_id",
            schema: "tablinum",
            table: "jobs",
            column: "thing_id");

        migrationBuilder.CreateIndex(
            name: "IX_papers_thing_id",
            schema: "tablinum",
            table: "papers",
            column: "thing_id");

        migrationBuilder.CreateIndex(
            name: "IX_purchases_consumable_id",
            schema: "tablinum",
            table: "purchases",
            column: "consumable_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_done_on",
            schema: "tablinum",
            table: "work",
            column: "done_on");

        migrationBuilder.CreateIndex(
            name: "IX_work_job_id",
            schema: "tablinum",
            table: "work",
            column: "job_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_person_id",
            schema: "tablinum",
            table: "work",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_recorded_by",
            schema: "tablinum",
            table: "work",
            column: "recorded_by");

        migrationBuilder.CreateIndex(
            name: "IX_work_thing_id",
            schema: "tablinum",
            table: "work",
            column: "thing_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_trade_id",
            schema: "tablinum",
            table: "work",
            column: "trade_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_uses_consumable_id",
            schema: "tablinum",
            table: "work_uses",
            column: "consumable_id");

        // People are Foyer's. When one goes, their jobs are anyone's and what they did keeps their name.
        foreach (var (table, column) in new[] { ("jobs", "person_id"), ("work", "person_id"), ("work", "recorded_by") })
        {
            migrationBuilder.Sql($"ALTER TABLE tablinum.{table} ADD CONSTRAINT fk_{table}_{column} FOREIGN KEY ({column}) REFERENCES home.people (id) ON DELETE SET NULL");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "job_uses",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "paper_files",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "purchases",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "work_uses",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "papers",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "consumables",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "work",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "jobs",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "trades",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "things",
            schema: "tablinum");
    }
}
