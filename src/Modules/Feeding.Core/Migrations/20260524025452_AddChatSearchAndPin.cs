using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddChatSearchAndPin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "SearchVector",
                table: "ChatMessages",
                type: "tsvector",
                nullable: false)
                .Annotation("Npgsql:TsVectorConfig", "english")
                .Annotation("Npgsql:TsVectorProperties", new[] { "Content" });

            migrationBuilder.AddColumn<bool>(
                name: "IsPinned",
                table: "ChatConversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_SearchVector",
                table: "ChatMessages",
                column: "SearchVector")
                .Annotation("Npgsql:IndexMethod", "GIN");

            migrationBuilder.CreateIndex(
                name: "IX_ChatConversations_IsPinned_UpdatedAt",
                table: "ChatConversations",
                columns: new[] { "IsPinned", "UpdatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChatMessages_SearchVector",
                table: "ChatMessages");

            migrationBuilder.DropIndex(
                name: "IX_ChatConversations_IsPinned_UpdatedAt",
                table: "ChatConversations");

            migrationBuilder.DropColumn(
                name: "SearchVector",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "IsPinned",
                table: "ChatConversations");
        }
    }
}
