using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddPumpSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BFDurationMinutes",
                table: "FeedingEntries",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PumpSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StartTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TotalDurationMinutes = table.Column<int>(type: "integer", nullable: true),
                    LeftBreastVolume = table.Column<decimal>(type: "numeric(6,1)", precision: 6, scale: 1, nullable: true),
                    RightBreastVolume = table.Column<decimal>(type: "numeric(6,1)", precision: 6, scale: 1, nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PumpSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PumpSessionSegments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PumpSessionId = table.Column<int>(type: "integer", nullable: false),
                    StartTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Breast = table.Column<string>(type: "text", nullable: false),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PumpSessionSegments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PumpSessionSegments_PumpSessions_PumpSessionId",
                        column: x => x.PumpSessionId,
                        principalTable: "PumpSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PumpSessionSegments_PumpSessionId",
                table: "PumpSessionSegments",
                column: "PumpSessionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PumpSessionSegments");

            migrationBuilder.DropTable(
                name: "PumpSessions");

            migrationBuilder.DropColumn(
                name: "BFDurationMinutes",
                table: "FeedingEntries");
        }
    }
}
