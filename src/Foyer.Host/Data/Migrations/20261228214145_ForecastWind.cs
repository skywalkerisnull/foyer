using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228214145_ForecastWind : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "forecast_wind_kmh",
            schema: "home",
            table: "weather_hours",
            type: "numeric(5,1)",
            precision: 5,
            scale: 1,
            nullable: true);
        // Those to come are all forecast; a sensor's are past.
        migrationBuilder.Sql("UPDATE home.weather_hours SET forecast_wind_kmh = wind_kmh WHERE forecast");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "forecast_wind_kmh",
            schema: "home",
            table: "weather_hours");
    }
}
