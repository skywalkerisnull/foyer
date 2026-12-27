using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class RemoveStaffInitials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StaffInitials",
                table: "FeedingEntries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StaffInitials",
                table: "FeedingEntries",
                type: "text",
                nullable: true);
        }
    }
}
