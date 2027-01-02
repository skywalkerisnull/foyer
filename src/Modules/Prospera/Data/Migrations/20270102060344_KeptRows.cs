using System;
using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>What "start again" keeps, as a home's rows in place of a schema for each copy. Those there are stay, and can be put back until their days are over.</summary>
[CopiesFit(true, because: "it adds only where copies are kept")]
public partial class _20270102060344_KeptRows : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "kept_rows",
            columns: table => new
            {
                copy_id = table.Column<Guid>(type: "uuid", nullable: false),
                table_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false),
                row = table.Column<string>(type: "jsonb", nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kept_rows", x => new { x.copy_id, x.table_name, x.number });
            });

        migrationBuilder.CreateTable(
            name: "kept_tables",
            columns: table => new
            {
                copy_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                columns = table.Column<string[]>(type: "text[]", nullable: false),
                types = table.Column<string[]>(type: "text[]", nullable: false),
                rows = table.Column<long>(type: "bigint", nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kept_tables", x => new { x.copy_id, x.name });
            });

        migrationBuilder.KeepNewTablesApart("prospera", "kept_rows", "kept_tables");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kept_rows");

        migrationBuilder.DropTable(
            name: "kept_tables");
    }
}
