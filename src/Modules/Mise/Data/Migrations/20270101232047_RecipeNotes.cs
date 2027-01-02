using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101232047_RecipeNotes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "note_waits_for",
            table: "cook_sessions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "added_seconds",
            table: "cook_session_timers",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "recipe_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: false),
                source = table.Column<short>(type: "smallint", nullable: false),
                state = table.Column<short>(type: "smallint", nullable: false),
                sent_to = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                made_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recipe_changes", x => x.id);
                table.CheckConstraint("ck_recipe_changes_state", "source IN (1, 2) AND state BETWEEN 1 AND 4");
                table.ForeignKey(
                    name: "FK_recipe_changes_people_made_by",
                    column: x => x.made_by,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_recipe_changes_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "recipe_change_lines",
            columns: table => new
            {
                changes_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<short>(type: "smallint", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                line = table.Column<short>(type: "smallint", nullable: false),
                pick_group = table.Column<string>(type: "text", nullable: false),
                before_text = table.Column<string>(type: "text", nullable: false),
                after_text = table.Column<string>(type: "text", nullable: false),
                before_minutes = table.Column<int>(type: "integer", nullable: false),
                after_minutes = table.Column<int>(type: "integer", nullable: false),
                note_id = table.Column<Guid>(type: "uuid", nullable: true),
                from_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                made = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recipe_change_lines", x => new { x.changes_id, x.number });
                table.CheckConstraint("ck_recipe_change_lines_kind", "kind BETWEEN 1 AND 3");
                table.ForeignKey(
                    name: "FK_recipe_change_lines_recipe_changes_changes_id",
                    column: x => x.changes_id,
                    principalTable: "recipe_changes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "recipe_notes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: false),
                text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                session_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                changes_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recipe_notes", x => x.id);
                table.ForeignKey(
                    name: "FK_recipe_notes_cook_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "cook_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_recipe_notes_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_recipe_notes_recipe_changes_changes_id",
                    column: x => x.changes_id,
                    principalTable: "recipe_changes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_recipe_notes_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_recipe_changes_made_by",
            table: "recipe_changes",
            column: "made_by");

        migrationBuilder.CreateIndex(
            name: "IX_recipe_changes_recipe_id_state",
            table: "recipe_changes",
            columns: new[] { "recipe_id", "state" });

        migrationBuilder.CreateIndex(
            name: "IX_recipe_notes_changes_id",
            table: "recipe_notes",
            column: "changes_id");

        migrationBuilder.CreateIndex(
            name: "IX_recipe_notes_person_id",
            table: "recipe_notes",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_recipe_notes_recipe_id_created_at",
            table: "recipe_notes",
            columns: new[] { "recipe_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "IX_recipe_notes_session_id",
            table: "recipe_notes",
            column: "session_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "recipe_change_lines");

        migrationBuilder.DropTable(
            name: "recipe_notes");

        migrationBuilder.DropTable(
            name: "recipe_changes");

        migrationBuilder.DropColumn(
            name: "note_waits_for",
            table: "cook_sessions");

        migrationBuilder.DropColumn(
            name: "added_seconds",
            table: "cook_session_timers");
    }
}
