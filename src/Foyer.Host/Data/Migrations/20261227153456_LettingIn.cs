using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227153456_LettingIn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
            // A yes to a part did nothing for a child in an adults' one until now. None said then lets anyone in.
            migrationBuilder.Sql("DELETE FROM home.person_access WHERE allowed AND position('.' in what) = 0");

        migrationBuilder.AddColumn<bool>(
            name: "let_in_only",
            schema: "home",
            table: "parts",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "access_changes",
            schema: "home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                who = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                by_whom = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                allowed = table.Column<bool>(type: "boolean", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_access_changes", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_access_changes_part_id",
            schema: "home",
            table: "access_changes",
            columns: new[] { "part", "id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "access_changes",
            schema: "home");

        migrationBuilder.DropColumn(
            name: "let_in_only",
            schema: "home",
            table: "parts");
    }
}
