using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227090251_Assistants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "assistant_acts",
            schema: "home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                assistant = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                tool = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                looked = table.Column<bool>(type: "boolean", nullable: false),
                outcome = table.Column<short>(type: "smallint", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_assistant_acts", x => x.id);
                table.CheckConstraint("ck_assistant_acts_outcome", "outcome BETWEEN 1 AND 4");
                table.ForeignKey(
                    name: "FK_assistant_acts_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "assistant_asks",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                assistant = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                change = table.Column<bool>(type: "boolean", nullable: false),
                tool = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                arguments = table.Column<string>(type: "text", nullable: true),
                says = table.Column<string>(type: "text", nullable: true),
                state = table.Column<short>(type: "smallint", nullable: false),
                asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                runs_out_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_assistant_asks", x => x.id);
                table.CheckConstraint("ck_assistant_asks_state", "state BETWEEN 1 AND 5");
                table.ForeignKey(
                    name: "FK_assistant_asks_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "assistant_grants",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                assistant = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                may_change = table.Column<bool>(type: "boolean", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                given_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_assistant_grants", x => new { x.person_id, x.assistant, x.part });
                table.ForeignKey(
                    name: "FK_assistant_grants_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_assistant_acts_at",
            schema: "home",
            table: "assistant_acts",
            column: "at");

        migrationBuilder.CreateIndex(
            name: "IX_assistant_acts_person_id_id",
            schema: "home",
            table: "assistant_acts",
            columns: new[] { "person_id", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_assistant_asks_person_id_state",
            schema: "home",
            table: "assistant_asks",
            columns: new[] { "person_id", "state" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "assistant_acts",
            schema: "home");

        migrationBuilder.DropTable(
            name: "assistant_asks",
            schema: "home");

        migrationBuilder.DropTable(
            name: "assistant_grants",
            schema: "home");
    }
}
