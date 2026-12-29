using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy has no choice of reminders, so its bills go by their size, and nobody has been told of any")]
public partial class _20261229032757_BillReminders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "remind_days",
            table: "recurring_items",
            type: "smallint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "bill_reminders",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                what = table.Column<Guid>(type: "uuid", nullable: false),
                due = table.Column<DateOnly>(type: "date", nullable: false),
                telling = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                notice = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                over = table.Column<bool>(type: "boolean", nullable: false),
                again = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bill_reminders", x => new { x.person_id, x.what, x.due, x.telling });
                table.ForeignKey(
                    name: "FK_bill_reminders_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_recurring_items_remind",
            table: "recurring_items",
            sql: "remind_days BETWEEN -1 AND 28");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "bill_reminders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_recurring_items_remind",
            table: "recurring_items");

        migrationBuilder.DropColumn(
            name: "remind_days",
            table: "recurring_items");
    }
}
