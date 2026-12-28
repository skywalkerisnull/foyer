using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228042020_ModelUse : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "model_use",
            schema: "home",
            columns: table => new
            {
                use = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                day = table.Column<DateOnly>(type: "date", nullable: false),
                asked = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_model_use", x => new { x.use, x.day });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "model_use",
            schema: "home");
    }
}
