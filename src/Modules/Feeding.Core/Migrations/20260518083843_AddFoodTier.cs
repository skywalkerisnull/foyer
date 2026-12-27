using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodTier : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Tier",
                table: "SolidFoods",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Food");

            // Backfill: anything that is a hierarchy root (no incoming
            // SolidFoodHierarchy parent link) is an Ingredient — that's the
            // semantic "Wheat / Egg / Cow's milk" tier. Everything else is a
            // Food. Users can re-classify via the manage-foods UI afterwards.
            migrationBuilder.Sql("""
                UPDATE "SolidFoods" SET "Tier" = 'Ingredient'
                WHERE "Id" NOT IN (SELECT "ChildId" FROM "SolidFoodHierarchy");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_SolidFoods_Tier",
                table: "SolidFoods",
                column: "Tier");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SolidFoods_Tier",
                table: "SolidFoods");

            migrationBuilder.DropColumn(
                name: "Tier",
                table: "SolidFoods");
        }
    }
}
