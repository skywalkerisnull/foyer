using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101193915_FavouriteMade : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "pizza_made",
            columns: table => new
            {
                pizza_id = table.Column<Guid>(type: "uuid", nullable: false),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: false),
                picks = table.Column<string[]>(type: "text[]", nullable: true),
                pick_groups = table.Column<string[]>(type: "text[]", nullable: true),
                doneness = table.Column<short>(type: "smallint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pizza_made", x => new { x.pizza_id, x.recipe_id });
                table.ForeignKey(
                    name: "FK_pizza_made_pizzas_pizza_id",
                    column: x => x.pizza_id,
                    principalTable: "pizzas",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_pizza_made_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_pizza_made_recipe_id",
            table: "pizza_made",
            column: "recipe_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "pizza_made");
    }
}
