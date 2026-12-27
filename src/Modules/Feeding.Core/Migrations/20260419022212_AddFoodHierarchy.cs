using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodHierarchy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SolidFoodHierarchy",
                columns: table => new
                {
                    ParentId = table.Column<int>(type: "integer", nullable: false),
                    ChildId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SolidFoodHierarchy", x => new { x.ParentId, x.ChildId });
                    table.ForeignKey(
                        name: "FK_SolidFoodHierarchy_SolidFoods_ChildId",
                        column: x => x.ChildId,
                        principalTable: "SolidFoods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SolidFoodHierarchy_SolidFoods_ParentId",
                        column: x => x.ParentId,
                        principalTable: "SolidFoods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SolidFoodHierarchy_ChildId",
                table: "SolidFoodHierarchy",
                column: "ChildId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SolidFoodHierarchy");
        }
    }
}
