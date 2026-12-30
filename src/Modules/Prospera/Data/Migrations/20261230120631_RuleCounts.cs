using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "a number from a question an assistant asked before is in no older copy, and is only for some hours")]
public partial class _20261230120631_RuleCounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "rule_counts",
            columns: table => new
            {
                id = table.Column<byte[]>(type: "bytea", nullable: false),
                count = table.Column<int>(type: "integer", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rule_counts", x => x.id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "rule_counts");
    }
}
