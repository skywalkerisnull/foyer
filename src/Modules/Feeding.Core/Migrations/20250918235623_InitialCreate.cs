using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FeedingEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsBF = table.Column<bool>(type: "boolean", nullable: false),
                    IsEBM = table.Column<bool>(type: "boolean", nullable: false),
                    IsIF = table.Column<bool>(type: "boolean", nullable: false),
                    SuckingCode = table.Column<string>(type: "text", nullable: true),
                    AmountFormula = table.Column<string>(type: "text", nullable: true),
                    AmountEBM = table.Column<string>(type: "text", nullable: true),
                    WetNappies = table.Column<string>(type: "text", nullable: true),
                    DirtyNappies = table.Column<string>(type: "text", nullable: true),
                    NappiesColour = table.Column<string>(type: "text", nullable: true),
                    Bowels = table.Column<string>(type: "text", nullable: true),
                    ClinicalComments = table.Column<string>(type: "text", nullable: true),
                    StaffInitials = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedingEntries", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeedingEntries");
        }
    }
}
