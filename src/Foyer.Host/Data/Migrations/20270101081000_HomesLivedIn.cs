using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270101081000_HomesLivedIn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "homes",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                from_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                until_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                look_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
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
                source = table.Column<short>(type: "smallint", nullable: false),
                house_weather = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                rain_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                wind_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                gust_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                temperature_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                humidity_sensor = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                fill_in = table.Column<bool>(type: "boolean", nullable: false),
                house_credit = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_homes", x => x.id);
                table.CheckConstraint("ck_homes_dates", "until_at IS NULL OR from_at IS NULL OR from_at < until_at");
                table.CheckConstraint("ck_homes_where", "latitude_tenths BETWEEN -900 AND 900 AND longitude_tenths BETWEEN -1800 AND 1800");
            });

        migrationBuilder.CreateTable(
            name: "home_months",
            schema: "home",
            columns: table => new
            {
                month = table.Column<short>(type: "smallint", nullable: false),
                home_id = table.Column<Guid>(type: "uuid", nullable: false),
                mean_min_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: false),
                mean_max_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: false),
                mean_rain_mm = table.Column<decimal>(type: "numeric(6,1)", precision: 6, scale: 1, nullable: false),
                mean_et0_mm = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                frost_nights = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_home_months", x => new { x.home_id, x.month });
                table.CheckConstraint("ck_home_months_month", "month BETWEEN 1 AND 12");
                table.ForeignKey(
                    name: "FK_home_months_homes_home_id",
                    column: x => x.home_id,
                    principalSchema: "home",
                    principalTable: "homes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "moves",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                from_home = table.Column<Guid>(type: "uuid", nullable: false),
                to_home = table.Column<Guid>(type: "uuid", nullable: false),
                day = table.Column<DateOnly>(type: "date", nullable: false),
                planned_by = table.Column<Guid>(type: "uuid", nullable: true),
                planned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                switched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                switched_by = table.Column<Guid>(type: "uuid", nullable: true),
                taken_back_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                taken_back_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_moves", x => x.id);
                table.ForeignKey(
                    name: "FK_moves_homes_from_home",
                    column: x => x.from_home,
                    principalSchema: "home",
                    principalTable: "homes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_moves_homes_to_home",
                    column: x => x.to_home,
                    principalSchema: "home",
                    principalTable: "homes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_moves_people_planned_by",
                    column: x => x.planned_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_moves_people_switched_by",
                    column: x => x.switched_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_moves_people_taken_back_by",
                    column: x => x.taken_back_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_moves_from_home",
            schema: "home",
            table: "moves",
            column: "from_home");

        migrationBuilder.CreateIndex(
            name: "IX_moves_planned_by",
            schema: "home",
            table: "moves",
            column: "planned_by");

        migrationBuilder.CreateIndex(
            name: "IX_moves_switched_by",
            schema: "home",
            table: "moves",
            column: "switched_by");

        migrationBuilder.CreateIndex(
            name: "IX_moves_taken_back_by",
            schema: "home",
            table: "moves",
            column: "taken_back_by");

        migrationBuilder.CreateIndex(
            name: "IX_moves_to_home",
            schema: "home",
            table: "moves",
            column: "to_home",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "home_months",
            schema: "home");

        migrationBuilder.DropTable(
            name: "moves",
            schema: "home");

        migrationBuilder.DropTable(
            name: "homes",
            schema: "home");
    }
}
