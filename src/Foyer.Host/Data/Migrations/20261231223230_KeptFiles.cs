using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261231223230_KeptFiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "files",
            schema: "home",
            columns: table => new
            {
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                size = table.Column<long>(type: "bigint", nullable: false),
                bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                kept_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_files", x => x.name);
            });

        migrationBuilder.CreateTable(
            name: "files_looked_at",
            schema: "home",
            columns: table => new
            {
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                store = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                wrong = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                missing = table.Column<int>(type: "integer", nullable: false),
                others = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_files_looked_at", x => x.part);
            });

        migrationBuilder.CreateTable(
            name: "files_mark",
            schema: "home",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                mark = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_files_mark", x => x.id);
                table.CheckConstraint("ck_files_mark_one", "id = 1");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "files",
            schema: "home");

        migrationBuilder.DropTable(
            name: "files_looked_at",
            schema: "home");

        migrationBuilder.DropTable(
            name: "files_mark",
            schema: "home");
    }
}
