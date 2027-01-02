using System;
using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>What one container has to know of another: what waits between two pages, and which version of the records is current (docs/design/homes-apart.md, step 13).</summary>
public partial class _20270102100500_SeveralContainers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "HeldFiles",
            columns: table => new
            {
                Person = table.Column<string>(type: "text", nullable: false),
                What = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Content = table.Column<byte[]>(type: "bytea", nullable: false),
                Until = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HeldFiles", x => new { x.Person, x.What });
            });

        migrationBuilder.CreateTable(
            name: "RecordsVersions",
            columns: table => new
            {
                What = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Number = table.Column<long>(type: "bigint", nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RecordsVersions", x => x.What);
            });

        migrationBuilder.KeepNewTablesApart(_20270102091236_KeptApart.Schema, "HeldFiles", "RecordsVersions");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "HeldFiles");

        migrationBuilder.DropTable(
            name: "RecordsVersions");
    }
}
