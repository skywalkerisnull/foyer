using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddChatMessageWorking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WorkingJson",
                table: "ChatMessages",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WorkingJson",
                table: "ChatMessages");
        }
    }
}
