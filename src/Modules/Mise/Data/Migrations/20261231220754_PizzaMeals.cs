using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261231220754_PizzaMeals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "base_mm",
            table: "recipes",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "bases",
            table: "recipes",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "pizza_mm",
            table: "meal_entries",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "pizzas_tonight",
            table: "meal_entries",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "pizza_mm",
            table: "cook_sessions",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "pizzas",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                session_id = table.Column<Guid>(type: "uuid", nullable: true),
                position = table.Column<short>(type: "smallint", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                name_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                count = table.Column<int>(type: "integer", nullable: false),
                written_mm = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pizzas", x => x.id);
                table.CheckConstraint("ck_pizzas", "NOT (entry_id IS NOT NULL AND session_id IS NOT NULL) AND count BETWEEN 1 AND 40 AND (written_mm = 0 OR written_mm BETWEEN 100 AND 600)");
                table.ForeignKey(
                    name: "FK_pizzas_cook_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "cook_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_pizzas_meal_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "pizza_toppings",
            columns: table => new
            {
                pizza_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                original_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                second_quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                second_unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pizza_toppings", x => new { x.pizza_id, x.position });
                table.CheckConstraint("ck_pizza_toppings_second", "(second_quantity IS NULL AND second_unit = '') OR (second_quantity > 0 AND second_unit <> '' AND quantity IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_pizza_toppings_pizzas_pizza_id",
                    column: x => x.pizza_id,
                    principalTable: "pizzas",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_recipes_bases",
            table: "recipes",
            sql: "(bases = 0 AND base_mm = 0) OR (bases BETWEEN 1 AND 50 AND base_mm BETWEEN 100 AND 600)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_meal_entries_pizza",
            table: "meal_entries",
            sql: "(pizza_mm IS NULL AND pizzas_tonight IS NULL) OR (kind = 1 AND with_entry_id IS NULL AND NOT freezer_cook AND pizza_mm BETWEEN 100 AND 600 AND (pizzas_tonight IS NULL OR pizzas_tonight BETWEEN 0 AND 40))");

        migrationBuilder.CreateIndex(
            name: "IX_pizzas_entry_id",
            table: "pizzas",
            column: "entry_id");

        migrationBuilder.CreateIndex(
            name: "IX_pizzas_session_id",
            table: "pizzas",
            column: "session_id");

        migrationBuilder.CreateIndex(
            name: "ux_pizzas_kept_name",
            table: "pizzas",
            column: "name_key",
            unique: true,
            filter: "entry_id IS NULL AND session_id IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "pizza_toppings");

        migrationBuilder.DropTable(
            name: "pizzas");

        migrationBuilder.DropCheckConstraint(
            name: "ck_recipes_bases",
            table: "recipes");

        migrationBuilder.DropCheckConstraint(
            name: "ck_meal_entries_pizza",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "base_mm",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "bases",
            table: "recipes");

        migrationBuilder.DropColumn(
            name: "pizza_mm",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "pizzas_tonight",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "pizza_mm",
            table: "cook_sessions");
    }
}
