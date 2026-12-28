using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228072412_Weather : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "climate_months",
            schema: "home",
            columns: table => new
            {
                month = table.Column<short>(type: "smallint", nullable: false),
                mean_min_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: false),
                mean_max_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: false),
                mean_rain_mm = table.Column<decimal>(type: "numeric(6,1)", precision: 6, scale: 1, nullable: false),
                mean_et0_mm = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                frost_nights = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_climate_months", x => x.month);
                table.CheckConstraint("ck_climate_months_month", "month BETWEEN 1 AND 12");
            });

        migrationBuilder.CreateTable(
            name: "weather_days",
            schema: "home",
            columns: table => new
            {
                day = table.Column<DateOnly>(type: "date", nullable: false),
                min_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                max_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                rain_mm = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: true),
                et0_mm = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                et0_rough = table.Column<bool>(type: "boolean", nullable: false),
                gust_kmh = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                hours = table.Column<short>(type: "smallint", nullable: false),
                forecast = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_weather_days", x => x.day);
            });

        migrationBuilder.CreateTable(
            name: "weather_hours",
            schema: "home",
            columns: table => new
            {
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                temperature_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                humidity_pct = table.Column<short>(type: "smallint", nullable: true),
                dew_point_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                rain_mm = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                rain_chance_pct = table.Column<short>(type: "smallint", nullable: true),
                wind_kmh = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                gust_kmh = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                wind_from_deg = table.Column<short>(type: "smallint", nullable: true),
                cloud_pct = table.Column<short>(type: "smallint", nullable: true),
                et0_mm = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                soil_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                forecast = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_weather_hours", x => x.at);
            });

        migrationBuilder.CreateTable(
            name: "weather_place",
            schema: "home",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                town = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                latitude_tenths = table.Column<short>(type: "smallint", nullable: false),
                longitude_tenths = table.Column<short>(type: "smallint", nullable: false),
                elevation_m = table.Column<short>(type: "smallint", nullable: true),
                climate = table.Column<short>(type: "smallint", nullable: false),
                suggested_climate = table.Column<short>(type: "smallint", nullable: false),
                first_frost = table.Column<DateOnly>(type: "date", nullable: true),
                last_frost = table.Column<DateOnly>(type: "date", nullable: true),
                own_first_frost = table.Column<DateOnly>(type: "date", nullable: true),
                own_last_frost = table.Column<DateOnly>(type: "date", nullable: true),
                climate_from = table.Column<DateOnly>(type: "date", nullable: true),
                climate_to = table.Column<DateOnly>(type: "date", nullable: true),
                set_by = table.Column<Guid>(type: "uuid", nullable: true),
                set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                next_fetch_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_tried_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_ok_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                failures = table.Column<short>(type: "smallint", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                source = table.Column<short>(type: "smallint", nullable: false),
                house_weather = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                rain_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                wind_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                gust_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                temperature_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                humidity_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                fill_in = table.Column<bool>(type: "boolean", nullable: false),
                house_credit = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                trouble = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_weather_place", x => x.id);
                table.CheckConstraint("ck_weather_place_climate", "climate BETWEEN 0 AND 5 AND suggested_climate BETWEEN 0 AND 5");
                table.CheckConstraint("ck_weather_place_height", "elevation_m BETWEEN 0 AND 5000 AND elevation_m % 50 = 0");
                table.CheckConstraint("ck_weather_place_one", "id = 1");
                table.CheckConstraint("ck_weather_place_own_frost", "(own_first_frost IS NULL) = (own_last_frost IS NULL)");
                table.CheckConstraint("ck_weather_place_source", "source BETWEEN 0 AND 2 AND (source = 2) = (house_weather IS NOT NULL) AND (source = 2 OR NOT fill_in)");
                table.CheckConstraint("ck_weather_place_where", "latitude_tenths BETWEEN -900 AND 900 AND longitude_tenths BETWEEN -1800 AND 1800");
                table.ForeignKey(
                    name: "FK_weather_place_people_set_by",
                    column: x => x.set_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_weather_place_set_by",
            schema: "home",
            table: "weather_place",
            column: "set_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "climate_months",
            schema: "home");

        migrationBuilder.DropTable(
            name: "weather_days",
            schema: "home");

        migrationBuilder.DropTable(
            name: "weather_hours",
            schema: "home");

        migrationBuilder.DropTable(
            name: "weather_place",
            schema: "home");
    }
}
