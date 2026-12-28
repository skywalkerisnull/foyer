using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261228065344_Places : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "count",
            schema: "potager",
            table: "plantings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "layout",
            schema: "potager",
            table: "plantings",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<int>(
            name: "plot_length_cm",
            schema: "potager",
            table: "plantings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "plot_width_cm",
            schema: "potager",
            table: "plantings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "plot_x_cm",
            schema: "potager",
            table: "plantings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "plot_y_cm",
            schema: "potager",
            table: "plantings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "row_spacing_cm",
            schema: "potager",
            table: "plantings",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "spacing_cm",
            schema: "potager",
            table: "plantings",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_plantings_area",
            schema: "potager",
            table: "plantings",
            sql: "num_nulls(plot_x_cm, plot_y_cm, plot_width_cm, plot_length_cm) IN (0, 4) AND plot_x_cm >= 0 AND plot_y_cm >= 0 AND plot_width_cm > 0 AND plot_length_cm > 0");

        migrationBuilder.AddCheckConstraint(
            name: "ck_plantings_layout",
            schema: "potager",
            table: "plantings",
            sql: "layout BETWEEN 0 AND 2 AND spacing_cm > 0 AND row_spacing_cm > 0 AND count > 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_plantings_area",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plantings_layout",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "count",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "layout",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "plot_length_cm",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "plot_width_cm",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "plot_x_cm",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "plot_y_cm",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "row_spacing_cm",
            schema: "potager",
            table: "plantings");

        migrationBuilder.DropColumn(
            name: "spacing_cm",
            schema: "potager",
            table: "plantings");
    }
}
