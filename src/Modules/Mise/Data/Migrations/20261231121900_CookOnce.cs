using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261231121900_CookOnce : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_cook_sessions_inputs",
            table: "cook_sessions");

        migrationBuilder.AddColumn<int>(
            name: "later_servings",
            table: "cook_sessions",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "cook_once",
            columns: table => new
            {
                later_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                first_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                state = table.Column<short>(type: "smallint", nullable: false),
                picks = table.Column<string[]>(type: "text[]", nullable: true),
                said_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                said_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cook_once", x => new { x.later_entry_id, x.first_entry_id });
                table.CheckConstraint("ck_cook_once_state", "state IN (1, 2)");
                table.ForeignKey(
                    name: "FK_cook_once_meal_entries_first_entry_id",
                    column: x => x.first_entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_cook_once_meal_entries_later_entry_id",
                    column: x => x.later_entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_cook_sessions_inputs",
            table: "cook_sessions",
            sql: "servings BETWEEN 1 AND 100 AND extra_to_freeze BETWEEN 0 AND 100 AND later_servings BETWEEN 0 AND 100 AND state IN (1, 2) AND NOT (serve_time IS NOT NULL AND start_time IS NOT NULL)");

        migrationBuilder.CreateIndex(
            name: "IX_cook_once_first_entry_id",
            table: "cook_once",
            column: "first_entry_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "cook_once");

        migrationBuilder.DropCheckConstraint(
            name: "ck_cook_sessions_inputs",
            table: "cook_sessions");

        migrationBuilder.DropColumn(
            name: "later_servings",
            table: "cook_sessions");

        migrationBuilder.AddCheckConstraint(
            name: "ck_cook_sessions_inputs",
            table: "cook_sessions",
            sql: "servings BETWEEN 1 AND 100 AND extra_to_freeze BETWEEN 0 AND 100 AND state IN (1, 2) AND NOT (serve_time IS NOT NULL AND start_time IS NOT NULL)");
    }
}
