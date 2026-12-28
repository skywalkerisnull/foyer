using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227214432_Lumen : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "lumen_conversations",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lumen_conversations", x => x.id);
                table.ForeignKey(
                    name: "FK_lumen_conversations_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "lumen_use",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                day = table.Column<DateOnly>(type: "date", nullable: false),
                answers = table.Column<int>(type: "integer", nullable: false),
                tokens_sent = table.Column<long>(type: "bigint", nullable: false),
                tokens_written = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lumen_use", x => new { x.person_id, x.day });
                table.ForeignKey(
                    name: "FK_lumen_use_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "lumen_messages",
            schema: "home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                question = table.Column<bool>(type: "boolean", nullable: false),
                text = table.Column<string>(type: "text", nullable: false),
                looked_at = table.Column<string[]>(type: "text[]", nullable: false),
                kept = table.Column<string[]>(type: "text[]", nullable: false),
                cut_short = table.Column<bool>(type: "boolean", nullable: false),
                problem = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lumen_messages", x => x.id);
                table.ForeignKey(
                    name: "FK_lumen_messages_lumen_conversations_conversation_id",
                    column: x => x.conversation_id,
                    principalSchema: "home",
                    principalTable: "lumen_conversations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "lumen_drafts",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                message_id = table.Column<long>(type: "bigint", nullable: false),
                place = table.Column<short>(type: "smallint", nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                tool = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                arguments = table.Column<string>(type: "text", nullable: true),
                lookups = table.Column<string>(type: "text", nullable: true),
                says = table.Column<string>(type: "text", nullable: false),
                instead = table.Column<Guid>(type: "uuid", nullable: true),
                state = table.Column<short>(type: "smallint", nullable: false),
                problem = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                runs_out_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lumen_drafts", x => x.id);
                table.CheckConstraint("ck_lumen_drafts_state", "state BETWEEN 1 AND 6");
                table.ForeignKey(
                    name: "FK_lumen_drafts_lumen_messages_message_id",
                    column: x => x.message_id,
                    principalSchema: "home",
                    principalTable: "lumen_messages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_lumen_conversations_person_id_asked_at",
            schema: "home",
            table: "lumen_conversations",
            columns: new[] { "person_id", "asked_at" });

        migrationBuilder.CreateIndex(
            name: "IX_lumen_drafts_message_id",
            schema: "home",
            table: "lumen_drafts",
            column: "message_id");

        migrationBuilder.CreateIndex(
            name: "IX_lumen_messages_conversation_id_id",
            schema: "home",
            table: "lumen_messages",
            columns: new[] { "conversation_id", "id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "lumen_drafts",
            schema: "home");

        migrationBuilder.DropTable(
            name: "lumen_use",
            schema: "home");

        migrationBuilder.DropTable(
            name: "lumen_messages",
            schema: "home");

        migrationBuilder.DropTable(
            name: "lumen_conversations",
            schema: "home");
    }
}
