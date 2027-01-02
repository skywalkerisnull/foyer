using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270102075821_TakenBack : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "taken_back",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                about = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                occasion = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_taken_back", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_taken_back_part",
            schema: "home",
            table: "taken_back",
            column: "part");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "taken_back",
            schema: "home");
    }
}
