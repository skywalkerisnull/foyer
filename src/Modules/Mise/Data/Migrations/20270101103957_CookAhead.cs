using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101103957_CookAhead : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<TimeOnly>(
            name: "cook_ahead_at",
            table: "meal_entries",
            type: "time without time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "cook_ahead_on",
            table: "meal_entries",
            type: "date",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_meal_entries_cook_ahead_on",
            table: "meal_entries",
            column: "cook_ahead_on",
            filter: "cook_ahead_on IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_meal_entries_cook_ahead",
            table: "meal_entries",
            sql: "(cook_ahead_on IS NULL) = (cook_ahead_at IS NULL) AND (cook_ahead_on IS NULL OR cook_ahead_on < date)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_meal_entries_cook_ahead_on",
            table: "meal_entries");

        migrationBuilder.DropCheckConstraint(
            name: "ck_meal_entries_cook_ahead",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "cook_ahead_at",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "cook_ahead_on",
            table: "meal_entries");
    }
}
