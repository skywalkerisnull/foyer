using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261231225215_RecipePhotos : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "files_to_remove",
            columns: table => new
            {
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_files_to_remove", x => x.name);
            });

        migrationBuilder.CreateTable(
            name: "recipe_photos",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                step_position = table.Column<int>(type: "integer", nullable: true),
                caption = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                width = table.Column<int>(type: "integer", nullable: false),
                height = table.Column<int>(type: "integer", nullable: false),
                small_width = table.Column<int>(type: "integer", nullable: false),
                small_height = table.Column<int>(type: "integer", nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recipe_photos", x => x.id);
                table.ForeignKey(
                    name: "FK_recipe_photos_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_files_to_remove_since",
            table: "files_to_remove",
            column: "since");

        migrationBuilder.CreateIndex(
            name: "IX_recipe_photos_recipe_id_position",
            table: "recipe_photos",
            columns: new[] { "recipe_id", "position" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "files_to_remove");

        migrationBuilder.DropTable(
            name: "recipe_photos");
    }
}
