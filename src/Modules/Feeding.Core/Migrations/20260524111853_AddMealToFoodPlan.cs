using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddMealToFoodPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "FoodId",
                table: "FoodPlans",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "MealId",
                table: "FoodPlans",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoodPlans_MealId",
                table: "FoodPlans",
                column: "MealId");

            migrationBuilder.AddForeignKey(
                name: "FK_FoodPlans_Meals_MealId",
                table: "FoodPlans",
                column: "MealId",
                principalTable: "Meals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FoodPlans_Meals_MealId",
                table: "FoodPlans");

            migrationBuilder.DropIndex(
                name: "IX_FoodPlans_MealId",
                table: "FoodPlans");

            migrationBuilder.DropColumn(
                name: "MealId",
                table: "FoodPlans");

            migrationBuilder.AlterColumn<int>(
                name: "FoodId",
                table: "FoodPlans",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
