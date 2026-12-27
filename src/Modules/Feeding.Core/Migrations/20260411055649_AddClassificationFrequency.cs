using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddClassificationFrequency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "DefaultFrequencyDays",
                table: "SolidFoods",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            // Clear all existing per-food frequencies so they inherit from classification
            migrationBuilder.Sql(@"UPDATE ""SolidFoods"" SET ""DefaultFrequencyDays"" = NULL;");

            migrationBuilder.AddColumn<int>(
                name: "DefaultFrequencyDays",
                table: "FoodClassifications",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DefaultFrequencyDays",
                table: "FoodClassifications");

            migrationBuilder.AlterColumn<int>(
                name: "DefaultFrequencyDays",
                table: "SolidFoods",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
