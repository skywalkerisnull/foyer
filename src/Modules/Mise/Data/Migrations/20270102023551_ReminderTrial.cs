using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270102023551_ReminderTrial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "reminder_trial",
            columns: table => new
            {
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                kind = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                about = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                old_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                new_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                outcome = table.Column<short>(type: "smallint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_reminder_trial", x => new { x.subject, x.kind, x.about, x.due_at });
            });

        migrationBuilder.CreateIndex(
            name: "IX_reminder_trial_seen_at",
            table: "reminder_trial",
            column: "seen_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "reminder_trial");
    }
}
