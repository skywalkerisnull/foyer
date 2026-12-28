using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228053153_ClearedAttention : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "cleared_attention",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                item = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cleared_attention", x => new { x.person_id, x.part, x.item });
                table.ForeignKey(
                    name: "FK_cleared_attention_people_person_id",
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
            name: "cleared_attention",
            schema: "home");
    }
}
