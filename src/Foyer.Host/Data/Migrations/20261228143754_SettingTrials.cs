using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228143754_SettingTrials : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "setting_trials",
            schema: "home",
            columns: table => new
            {
                setting = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                value_before = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_setting_trials", x => x.setting);
            });

        migrationBuilder.AddColumn<string>(
            name: "fixed_at",
            schema: "home",
            table: "setting_values",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "fixed_at",
            schema: "home",
            table: "setting_values");

        migrationBuilder.DropTable(
            name: "setting_trials",
            schema: "home");
    }
}
