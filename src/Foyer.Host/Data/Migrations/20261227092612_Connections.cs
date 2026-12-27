using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227092612_Connections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "connections",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                service = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                account = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                address = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                secret = table.Column<string>(type: "text", nullable: false),
                state = table.Column<short>(type: "smallint", nullable: false),
                connected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                worked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_connections", x => x.id);
                table.CheckConstraint("ck_connections_state", "state BETWEEN 1 AND 3");
                table.ForeignKey(
                    name: "FK_connections_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_connections_person_id",
            schema: "home",
            table: "connections",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_connections_service_person_id",
            schema: "home",
            table: "connections",
            columns: new[] { "service", "person_id" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "connections",
            schema: "home");
    }
}
