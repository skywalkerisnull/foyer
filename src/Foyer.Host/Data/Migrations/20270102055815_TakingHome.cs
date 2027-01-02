using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <summary>The copies of everything that adults have asked for (step 16 of keeping homes apart). The files themselves are where files are kept.</summary>
public partial class _20270102055815_TakingHome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "exports",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                asked_by = table.Column<Guid>(type: "uuid", nullable: true),
                asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                parts = table.Column<string[]>(type: "text[]", nullable: false),
                state = table.Column<short>(type: "smallint", nullable: false),
                taken_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                tries = table.Column<int>(type: "integer", nullable: false),
                done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                size = table.Column<long>(type: "bigint", nullable: false),
                problem = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_exports", x => x.id);
                table.CheckConstraint("ck_exports_state", "state BETWEEN 1 AND 3");
                table.ForeignKey(
                    name: "FK_exports_people_asked_by",
                    column: x => x.asked_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_exports_asked_by",
            schema: "home",
            table: "exports",
            column: "asked_by");
        migrationBuilder.KeepNewTablesApart(HomeDbContext.Schema, "exports");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "exports",
            schema: "home");
    }
}
