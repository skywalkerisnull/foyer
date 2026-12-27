using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodReactionSeverity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Severity",
                table: "FoodReactions",
                type: "text",
                nullable: false,
                defaultValue: "Mild");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Severity",
                table: "FoodReactions");
        }
    }
}
