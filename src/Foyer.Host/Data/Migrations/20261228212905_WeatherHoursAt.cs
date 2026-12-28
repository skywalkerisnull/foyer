using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228212905_WeatherHoursAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "hours_at",
            schema: "home",
            table: "weather_place",
            type: "timestamp with time zone",
            nullable: true);
        // Until the next fetch, as was said of them.
        migrationBuilder.Sql("UPDATE home.weather_place SET hours_at = last_ok_at WHERE EXISTS (SELECT 1 FROM home.weather_hours WHERE at > now())");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "hours_at",
            schema: "home",
            table: "weather_place");
    }
}
