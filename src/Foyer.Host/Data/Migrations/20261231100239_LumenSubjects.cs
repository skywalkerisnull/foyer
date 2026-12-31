using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261231100239_LumenSubjects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "about",
            schema: "home",
            table: "lumen_messages",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "seen",
            schema: "home",
            table: "lumen_messages",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "about",
            schema: "home",
            table: "lumen_messages");

        migrationBuilder.DropColumn(
            name: "seen",
            schema: "home",
            table: "lumen_messages");
    }
}
