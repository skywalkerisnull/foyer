using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <inheritdoc />
public partial class _20261227093907_AddSolidsClientIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "SolidFoods",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "SolidFoodLogs",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "UpdatedAt",
            table: "SolidFoodLogs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "Meals",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "MealLogs",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "UpdatedAt",
            table: "MealLogs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "FoodReactions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "FoodPlans",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "UpdatedAt",
            table: "FoodPlans",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SolidFoods_ClientId",
            table: "SolidFoods",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SolidFoodLogs_ClientId",
            table: "SolidFoodLogs",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Meals_ClientId",
            table: "Meals",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MealLogs_ClientId",
            table: "MealLogs",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FoodReactions_ClientId",
            table: "FoodReactions",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FoodPlans_ClientId",
            table: "FoodPlans",
            column: "ClientId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_SolidFoods_ClientId",
            table: "SolidFoods");

        migrationBuilder.DropIndex(
            name: "IX_SolidFoodLogs_ClientId",
            table: "SolidFoodLogs");

        migrationBuilder.DropIndex(
            name: "IX_Meals_ClientId",
            table: "Meals");

        migrationBuilder.DropIndex(
            name: "IX_MealLogs_ClientId",
            table: "MealLogs");

        migrationBuilder.DropIndex(
            name: "IX_FoodReactions_ClientId",
            table: "FoodReactions");

        migrationBuilder.DropIndex(
            name: "IX_FoodPlans_ClientId",
            table: "FoodPlans");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "SolidFoods");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "SolidFoodLogs");

        migrationBuilder.DropColumn(
            name: "UpdatedAt",
            table: "SolidFoodLogs");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "Meals");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "MealLogs");

        migrationBuilder.DropColumn(
            name: "UpdatedAt",
            table: "MealLogs");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "FoodReactions");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "FoodPlans");

        migrationBuilder.DropColumn(
            name: "UpdatedAt",
            table: "FoodPlans");
    }
}
