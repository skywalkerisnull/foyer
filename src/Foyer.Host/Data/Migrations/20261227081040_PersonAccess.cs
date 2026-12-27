using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227081040_PersonAccess : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "signed_in_as_adult",
            schema: "home",
            table: "people",
            type: "boolean",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "person_access",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                what = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                allowed = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_person_access", x => new { x.person_id, x.what });
                table.ForeignKey(
                    name: "FK_person_access_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "person_access",
            schema: "home");

        migrationBuilder.DropColumn(
            name: "signed_in_as_adult",
            schema: "home",
            table: "people");
    }
}
