using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228055404_Notices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "heard_back",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                turn = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                what = table.Column<short>(type: "smallint", nullable: false),
                kind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                about = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                occasion = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tries = table.Column<int>(type: "integer", nullable: false),
                next_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_heard_back", x => x.id);
                table.ForeignKey(
                    name: "FK_heard_back_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "notices",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                kind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                tag = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                item = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                about = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                occasion = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                words = table.Column<string>(type: "text", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_notices", x => x.id);
                table.ForeignKey(
                    name: "FK_notices_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_heard_back_part_turn",
            schema: "home",
            table: "heard_back",
            columns: new[] { "part", "turn" });

        migrationBuilder.CreateIndex(
            name: "IX_heard_back_person_id",
            schema: "home",
            table: "heard_back",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_notices_part_about",
            schema: "home",
            table: "notices",
            columns: new[] { "part", "about" });

        migrationBuilder.CreateIndex(
            name: "IX_notices_person_id_part_tag",
            schema: "home",
            table: "notices",
            columns: new[] { "person_id", "part", "tag" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_notices_until",
            schema: "home",
            table: "notices",
            column: "until");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "heard_back",
            schema: "home");

        migrationBuilder.DropTable(
            name: "notices",
            schema: "home");
    }
}
