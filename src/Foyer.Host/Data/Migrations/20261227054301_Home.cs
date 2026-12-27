using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227054301_Home : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "home");

        migrationBuilder.CreateTable(
            name: "parts",
            schema: "home",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                is_installed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                is_on = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                adults_only = table.Column<bool>(type: "boolean", nullable: false),
                features = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                instance = table.Column<Guid>(type: "uuid", nullable: true),
                seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                files = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_parts", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "people",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                name_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                role = table.Column<short>(type: "smallint", nullable: false),
                colour = table.Column<short>(type: "smallint", nullable: false),
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_people", x => x.id);
                table.CheckConstraint("ck_people_role", "role IN (1, 2)");
            });

        migrationBuilder.CreateTable(
            name: "sent_changes",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sent_changes", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_people_name_key",
            schema: "home",
            table: "people",
            column: "name_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_people_subject",
            schema: "home",
            table: "people",
            column: "subject",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sent_changes_received_at",
            schema: "home",
            table: "sent_changes",
            column: "received_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "parts",
            schema: "home");

        migrationBuilder.DropTable(
            name: "people",
            schema: "home");

        migrationBuilder.DropTable(
            name: "sent_changes",
            schema: "home");
    }
}
