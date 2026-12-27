using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227091442_Settings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "settings",
            schema: "home",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                usual = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_settings", x => x.id);
                table.ForeignKey(
                    name: "FK_settings_people_changed_by",
                    column: x => x.changed_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_settings_changed_by",
            schema: "home",
            table: "settings",
            column: "changed_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "settings",
            schema: "home");
    }
}
