using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261230085145_CookHelp : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "cook_help_messages",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                step_number = table.Column<short>(type: "smallint", nullable: false),
                question = table.Column<byte[]>(type: "bytea", nullable: false),
                answer = table.Column<byte[]>(type: "bytea", nullable: true),
                state = table.Column<short>(type: "smallint", nullable: false),
                problem = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                had_photo = table.Column<bool>(type: "boolean", nullable: false),
                sent_to = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cook_help_messages", x => x.id);
                table.CheckConstraint("ck_cook_help_messages_state", "state IN (1, 2, 3)");
                table.ForeignKey(
                    name: "FK_cook_help_messages_cook_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "cook_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_cook_help_messages_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "cook_help_uses",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                day = table.Column<DateOnly>(type: "date", nullable: false),
                asked = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cook_help_uses", x => new { x.person_id, x.day });
                table.ForeignKey(
                    name: "FK_cook_help_uses_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "cook_help_drafts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                text = table.Column<byte[]>(type: "bytea", nullable: false),
                minutes = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<short>(type: "smallint", nullable: false),
                problem = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                pressed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cook_help_drafts", x => x.id);
                table.CheckConstraint("ck_cook_help_drafts_kind", "kind IN (1, 2) AND state BETWEEN 1 AND 5");
                table.ForeignKey(
                    name: "FK_cook_help_drafts_cook_help_messages_message_id",
                    column: x => x.message_id,
                    principalTable: "cook_help_messages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "cook_help_photos",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: true),
                content = table.Column<byte[]>(type: "bytea", nullable: false),
                width = table.Column<int>(type: "integer", nullable: false),
                height = table.Column<int>(type: "integer", nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cook_help_photos", x => x.id);
                table.ForeignKey(
                    name: "FK_cook_help_photos_cook_help_messages_message_id",
                    column: x => x.message_id,
                    principalTable: "cook_help_messages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_cook_help_photos_cook_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "cook_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_cook_help_photos_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_cook_help_drafts_message_id",
            table: "cook_help_drafts",
            column: "message_id");

        migrationBuilder.CreateIndex(
            name: "IX_cook_help_messages_session_id_person_id_asked_at",
            table: "cook_help_messages",
            columns: new[] { "session_id", "person_id", "asked_at" });

        migrationBuilder.CreateIndex(
            name: "ux_cook_help_messages_asking",
            table: "cook_help_messages",
            column: "person_id",
            unique: true,
            filter: "state = 1");

        migrationBuilder.CreateIndex(
            name: "IX_cook_help_photos_message_id",
            table: "cook_help_photos",
            column: "message_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_cook_help_photos_person_id",
            table: "cook_help_photos",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "ux_cook_help_photos_waiting",
            table: "cook_help_photos",
            columns: new[] { "session_id", "person_id" },
            unique: true,
            filter: "message_id IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "cook_help_drafts");

        migrationBuilder.DropTable(
            name: "cook_help_photos");

        migrationBuilder.DropTable(
            name: "cook_help_uses");

        migrationBuilder.DropTable(
            name: "cook_help_messages");
    }
}
