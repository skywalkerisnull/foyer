using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228174310_Merges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "merge_requests",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                keep_id = table.Column<Guid>(type: "uuid", nullable: false),
                other_id = table.Column<Guid>(type: "uuid", nullable: false),
                asked_by = table.Column<Guid>(type: "uuid", nullable: false),
                asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_merge_requests", x => x.id);
                table.ForeignKey(
                    name: "FK_merge_requests_people_asked_by",
                    column: x => x.asked_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_merge_requests_people_keep_id",
                    column: x => x.keep_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_merge_requests_people_other_id",
                    column: x => x.other_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "merges",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                other_id = table.Column<Guid>(type: "uuid", nullable: false),
                other_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                by_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                by_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                by_issuer = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                by_object_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_merges", x => x.id);
                table.ForeignKey(
                    name: "FK_merges_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_merge_requests_asked_by",
            schema: "home",
            table: "merge_requests",
            column: "asked_by",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_merge_requests_keep_id",
            schema: "home",
            table: "merge_requests",
            column: "keep_id");

        migrationBuilder.CreateIndex(
            name: "IX_merge_requests_other_id",
            schema: "home",
            table: "merge_requests",
            column: "other_id");

        migrationBuilder.CreateIndex(
            name: "IX_merges_person_id",
            schema: "home",
            table: "merges",
            column: "person_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "merge_requests",
            schema: "home");

        migrationBuilder.DropTable(
            name: "merges",
            schema: "home");
    }
}
