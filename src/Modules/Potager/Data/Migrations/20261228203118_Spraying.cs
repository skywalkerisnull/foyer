using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228203118_Spraying : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "spray_products",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                name_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                used_for = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                rain_free_hours = table.Column<short>(type: "smallint", nullable: true),
                max_c = table.Column<short>(type: "smallint", nullable: true),
                bee_warning = table.Column<bool>(type: "boolean", nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_spray_products", x => x.id);
                table.CheckConstraint("ck_spray_products_max", "max_c BETWEEN 10 AND 45");
                table.CheckConstraint("ck_spray_products_rain_free", "rain_free_hours BETWEEN 1 AND 72");
            });

        migrationBuilder.CreateIndex(
            name: "IX_spray_products_name_key",
            schema: "potager",
            table: "spray_products",
            column: "name_key",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "spray_products",
            schema: "potager");
    }
}
