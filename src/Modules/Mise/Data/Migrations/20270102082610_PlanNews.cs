using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270102082610_PlanNews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "plan_news",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                what = table.Column<short>(type: "smallint", nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                actor_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plan_news", x => x.id);
                table.ForeignKey(
                    name: "FK_plan_news_meal_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_plan_news_entry_id",
            table: "plan_news",
            column: "entry_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "plan_news");
    }
}
