using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226092035_AddAssistantAccess : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "assistant_agreements",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                agreed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_assistant_agreements", x => x.person_id);
                table.CheckConstraint("ck_assistant_agreements_ends", "ends_at > agreed_at");
                table.ForeignKey(
                    name: "FK_assistant_agreements_people_person_id",
                    column: x => x.person_id,
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "assistant_calls",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                person_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                tool = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                from_date = table.Column<DateOnly>(type: "date", nullable: true),
                to_date = table.Column<DateOnly>(type: "date", nullable: true),
                rows = table.Column<int>(type: "integer", nullable: false),
                refused = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_assistant_calls", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_assistant_calls_at",
            table: "assistant_calls",
            column: "at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "assistant_agreements");

        migrationBuilder.DropTable(
            name: "assistant_calls");
    }
}
