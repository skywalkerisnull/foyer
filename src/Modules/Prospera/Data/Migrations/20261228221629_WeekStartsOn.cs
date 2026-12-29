using Prospera.Server.StartAgain;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "it only allows more than there was, and the day weeks start on is in no copy: every row is right whichever day that is")]
public partial class _20261228221629_WeekStartsOn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_envelopes_archived_from",
            table: "envelopes");

        migrationBuilder.DropCheckConstraint(
            name: "ck_envelopes_start_week",
            table: "envelopes");

        migrationBuilder.DropCheckConstraint(
            name: "ck_envelope_amounts_week",
            table: "envelope_amounts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_budgets_start_week",
            table: "budgets");

        migrationBuilder.CreateTable(
            name: "week_changes",
            columns: table => new
            {
                number = table.Column<int>(type: "integer", nullable: false),
                starts = table.Column<short>(type: "smallint", nullable: false),
                was = table.Column<short>(type: "smallint", nullable: false),
                changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_week_changes", x => x.number);
                table.CheckConstraint("ck_week_changes_days", "starts BETWEEN 0 AND 6 AND was BETWEEN 0 AND 6 AND starts <> was");
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_envelopes_archived_from",
            table: "envelopes",
            sql: "archived_from >= start_week");

        migrationBuilder.AddCheckConstraint(
            name: "ck_envelope_amounts_week",
            table: "envelope_amounts",
            sql: "weekly_cents >= 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Fails once any week has begun on another day. Going back is starting the older version, which reads these tables as they are, not this.
        migrationBuilder.DropTable(
            name: "week_changes");

        migrationBuilder.DropCheckConstraint(
            name: "ck_envelopes_archived_from",
            table: "envelopes");

        migrationBuilder.DropCheckConstraint(
            name: "ck_envelope_amounts_week",
            table: "envelope_amounts");

        migrationBuilder.AddCheckConstraint(
            name: "ck_envelopes_archived_from",
            table: "envelopes",
            sql: "EXTRACT(ISODOW FROM archived_from) = 1 AND archived_from >= start_week");

        migrationBuilder.AddCheckConstraint(
            name: "ck_envelopes_start_week",
            table: "envelopes",
            sql: "EXTRACT(ISODOW FROM start_week) = 1");

        migrationBuilder.AddCheckConstraint(
            name: "ck_envelope_amounts_week",
            table: "envelope_amounts",
            sql: "EXTRACT(ISODOW FROM from_week) = 1 AND weekly_cents >= 0");

        migrationBuilder.AddCheckConstraint(
            name: "ck_budgets_start_week",
            table: "budgets",
            sql: "EXTRACT(ISODOW FROM start_week) = 1");
    }
}
