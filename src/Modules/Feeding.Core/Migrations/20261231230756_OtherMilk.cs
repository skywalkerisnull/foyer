using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <inheritdoc />
public partial class _20261231230756_OtherMilk : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "OfFeedId",
            table: "SolidFoodLogs",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "OtherMilkFoodId",
            table: "FeedingEntries",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "OtherMilkMl",
            table: "FeedingEntries",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "UsualMilkFoodId",
            table: "Babies",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SolidFoodLogs_OfFeedId",
            table: "SolidFoodLogs",
            column: "OfFeedId");

        migrationBuilder.AddForeignKey(
            name: "FK_SolidFoodLogs_FeedingEntries_OfFeedId",
            table: "SolidFoodLogs",
            column: "OfFeedId",
            principalTable: "FeedingEntries",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_SolidFoodLogs_FeedingEntries_OfFeedId",
            table: "SolidFoodLogs");

        migrationBuilder.DropIndex(
            name: "IX_SolidFoodLogs_OfFeedId",
            table: "SolidFoodLogs");

        migrationBuilder.DropColumn(
            name: "OfFeedId",
            table: "SolidFoodLogs");

        migrationBuilder.DropColumn(
            name: "OtherMilkFoodId",
            table: "FeedingEntries");

        migrationBuilder.DropColumn(
            name: "OtherMilkMl",
            table: "FeedingEntries");

        migrationBuilder.DropColumn(
            name: "UsualMilkFoodId",
            table: "Babies");
    }
}
