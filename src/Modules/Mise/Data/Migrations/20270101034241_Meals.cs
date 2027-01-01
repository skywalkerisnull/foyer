using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101034241_Meals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ux_pizzas_kept_name",
            table: "pizzas");

        migrationBuilder.DropCheckConstraint(
            name: "ck_meal_entries_pizza",
            table: "meal_entries");

        migrationBuilder.AddColumn<string>(
            name: "each",
            table: "saved_meals",
            type: "character varying(30)",
            maxLength: 30,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string[]>(
            name: "other_names",
            table: "saved_meals",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'");

        migrationBuilder.AddColumn<bool>(
            name: "several",
            table: "saved_meals",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "several_count",
            table: "saved_meals",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "size_mm",
            table: "saved_meals",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "sized",
            table: "saved_meals",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "written_mm",
            table: "saved_meals",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "saved_meal_id",
            table: "pizzas",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "at_table",
            table: "pizza_toppings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "make",
            table: "pizza_toppings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<short>(
            name: "part",
            table: "pizza_toppings",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<Guid>(
            name: "recipe_id",
            table: "pizza_toppings",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "word",
            table: "pizza_toppings",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "each",
            table: "meal_entries",
            type: "character varying(30)",
            maxLength: 30,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<bool>(
            name: "for_choice",
            table: "meal_entries",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "meal_name",
            table: "meal_entries",
            type: "character varying(80)",
            maxLength: 80,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<Guid>(
            name: "saved_meal_id",
            table: "meal_entries",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "each",
            table: "cook_sessions",
            type: "character varying(30)",
            maxLength: 30,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "meal_name",
            table: "cook_sessions",
            type: "character varying(80)",
            maxLength: 80,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<int>(
            name: "recipe_servings",
            table: "cook_sessions",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "meal_lines",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                session_id = table.Column<Guid>(type: "uuid", nullable: true),
                freezer_batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                position = table.Column<int>(type: "integer", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                original_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                second_quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                second_unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: ""),
                part = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                word = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: ""),
                at_table = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: true),
                make = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_meal_lines", x => x.id);
                table.CheckConstraint("ck_meal_lines", "(entry_id IS NULL) <> (session_id IS NULL)");
                table.ForeignKey(
                    name: "FK_meal_lines_cook_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "cook_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_meal_lines_freezer_batches_freezer_batch_id",
                    column: x => x.freezer_batch_id,
                    principalTable: "freezer_batches",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_meal_lines_meal_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_meal_lines_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "saved_meal_parts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                saved_meal_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                word = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                pick_many = table.Column<bool>(type: "boolean", nullable: false),
                at_least = table.Column<int>(type: "integer", nullable: false),
                at_most = table.Column<int>(type: "integer", nullable: false),
                required = table.Column<bool>(type: "boolean", nullable: false),
                at_table = table.Column<bool>(type: "boolean", nullable: false),
                shared = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_saved_meal_parts", x => x.id);
                table.CheckConstraint("ck_saved_meal_parts", "kind BETWEEN 1 AND 12 AND at_least BETWEEN 0 AND 30 AND at_most BETWEEN 0 AND 30");
                table.ForeignKey(
                    name: "FK_saved_meal_parts_saved_meals_saved_meal_id",
                    column: x => x.saved_meal_id,
                    principalTable: "saved_meals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "saved_meal_choices",
            columns: table => new
            {
                position = table.Column<int>(type: "integer", nullable: false),
                part_id = table.Column<Guid>(type: "uuid", nullable: false),
                usual = table.Column<bool>(type: "boolean", nullable: false),
                can_buy = table.Column<bool>(type: "boolean", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                original_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                second_quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                second_unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: ""),
                part = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                word = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: ""),
                at_table = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: true),
                make = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_saved_meal_choices", x => new { x.part_id, x.position });
                table.ForeignKey(
                    name: "FK_saved_meal_choices_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_saved_meal_choices_saved_meal_parts_part_id",
                    column: x => x.part_id,
                    principalTable: "saved_meal_parts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ux_pizzas_kept_name",
            table: "pizzas",
            column: "name_key",
            unique: true,
            filter: "entry_id IS NULL AND session_id IS NULL AND saved_meal_id IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_pizzas_kind_name",
            table: "pizzas",
            columns: new[] { "saved_meal_id", "name_key" },
            unique: true,
            filter: "saved_meal_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_pizza_toppings_recipe_id",
            table: "pizza_toppings",
            column: "recipe_id");

        migrationBuilder.CreateIndex(
            name: "IX_meal_entries_saved_meal_id",
            table: "meal_entries",
            column: "saved_meal_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_meal_entries_pizza",
            table: "meal_entries",
            sql: "(pizza_mm IS NULL AND pizzas_tonight IS NULL) OR (kind IN (1, 5) AND with_entry_id IS NULL AND NOT freezer_cook AND (pizza_mm BETWEEN 100 AND 600 OR pizza_mm = 0) AND (pizzas_tonight IS NULL OR pizzas_tonight BETWEEN 0 AND 40))");

        migrationBuilder.CreateIndex(
            name: "IX_meal_lines_entry_id",
            table: "meal_lines",
            column: "entry_id");

        migrationBuilder.CreateIndex(
            name: "IX_meal_lines_freezer_batch_id",
            table: "meal_lines",
            column: "freezer_batch_id");

        migrationBuilder.CreateIndex(
            name: "IX_meal_lines_recipe_id",
            table: "meal_lines",
            column: "recipe_id");

        migrationBuilder.CreateIndex(
            name: "IX_meal_lines_session_id",
            table: "meal_lines",
            column: "session_id");

        migrationBuilder.CreateIndex(
            name: "IX_saved_meal_choices_recipe_id",
            table: "saved_meal_choices",
            column: "recipe_id");

        migrationBuilder.CreateIndex(
            name: "IX_saved_meal_parts_saved_meal_id",
            table: "saved_meal_parts",
            column: "saved_meal_id");

        migrationBuilder.AddForeignKey(
            name: "FK_meal_entries_saved_meals_saved_meal_id",
            table: "meal_entries",
            column: "saved_meal_id",
            principalTable: "saved_meals",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_pizza_toppings_recipes_recipe_id",
            table: "pizza_toppings",
            column: "recipe_id",
            principalTable: "recipes",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_pizzas_saved_meals_saved_meal_id",
            table: "pizzas",
            column: "saved_meal_id",
            principalTable: "saved_meals",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_meal_entries_saved_meals_saved_meal_id",
            table: "meal_entries");

        migrationBuilder.DropForeignKey(
            name: "FK_pizza_toppings_recipes_recipe_id",
            table: "pizza_toppings");

        migrationBuilder.DropForeignKey(
            name: "FK_pizzas_saved_meals_saved_meal_id",
            table: "pizzas");

        migrationBuilder.DropTable(
            name: "meal_lines");

        migrationBuilder.DropTable(
            name: "saved_meal_choices");

        migrationBuilder.DropTable(
            name: "saved_meal_parts");

        migrationBuilder.DropIndex(
            name: "ux_pizzas_kept_name",
            table: "pizzas");

        migrationBuilder.DropIndex(
            name: "ux_pizzas_kind_name",
            table: "pizzas");

        migrationBuilder.DropIndex(
            name: "IX_pizza_toppings_recipe_id",
            table: "pizza_toppings");

        migrationBuilder.DropIndex(
            name: "IX_meal_entries_saved_meal_id",
            table: "meal_entries");

        migrationBuilder.DropCheckConstraint(
            name: "ck_meal_entries_pizza",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "each",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "other_names",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "several",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "several_count",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "size_mm",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "sized",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "written_mm",
            table: "saved_meals");

        migrationBuilder.DropColumn(
            name: "saved_meal_id",
            table: "pizzas");

        migrationBuilder.DropColumn(
            name: "at_table",
            table: "pizza_toppings");

        migrationBuilder.DropColumn(
            name: "make",
            table: "pizza_toppings");

        migrationBuilder.DropColumn(
            name: "part",
            table: "pizza_toppings");

        migrationBuilder.DropColumn(
            name: "recipe_id",
            table: "pizza_toppings");

        migrationBuilder.DropColumn(
            name: "word",
            table: "pizza_toppings");

        migrationBuilder.DropColumn(
            name: "each",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "for_choice",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "meal_name",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "saved_meal_id",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "each",
            table: "cook_sessions");

        migrationBuilder.DropColumn(
            name: "meal_name",
            table: "cook_sessions");

        migrationBuilder.DropColumn(
            name: "recipe_servings",
            table: "cook_sessions");

        migrationBuilder.CreateIndex(
            name: "ux_pizzas_kept_name",
            table: "pizzas",
            column: "name_key",
            unique: true,
            filter: "entry_id IS NULL AND session_id IS NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_meal_entries_pizza",
            table: "meal_entries",
            sql: "(pizza_mm IS NULL AND pizzas_tonight IS NULL) OR (kind = 1 AND with_entry_id IS NULL AND NOT freezer_cook AND pizza_mm BETWEEN 100 AND 600 AND (pizzas_tonight IS NULL OR pizzas_tonight BETWEEN 0 AND 40))");
    }
}
