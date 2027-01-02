using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270102061057_ClosingHome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "closed_at",
            schema: "home",
            table: "households",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "closed_by",
            schema: "home",
            table: "households",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "deletes_at",
            schema: "home",
            table: "households",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "deleted_homes",
            schema: "home",
            columns: table => new
            {
                home = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_deleted_homes", x => x.home);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "deleted_homes",
            schema: "home");

        migrationBuilder.DropColumn(
            name: "closed_at",
            schema: "home",
            table: "households");

        migrationBuilder.DropColumn(
            name: "closed_by",
            schema: "home",
            table: "households");

        migrationBuilder.DropColumn(
            name: "deletes_at",
            schema: "home",
            table: "households");
    }
}
