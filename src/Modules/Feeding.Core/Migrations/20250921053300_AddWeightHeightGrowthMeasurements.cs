using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations
{
    /// <inheritdoc />
    public partial class AddWeightHeightGrowthMeasurements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HeightCentimeters",
                table: "Measurements");

            migrationBuilder.AlterColumn<decimal>(
                name: "WeightGrams",
                table: "Measurements",
                type: "numeric(8,1)",
                precision: 8,
                scale: 1,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(8,2)",
                oldPrecision: 8,
                oldScale: 2,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClothingDescription",
                table: "Measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ClothingWeightGrams",
                table: "Measurements",
                type: "numeric(6,1)",
                precision: 6,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "HeadCircumferenceCm",
                table: "Measurements",
                type: "numeric(5,1)",
                precision: 5,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "HeightCentimetres",
                table: "Measurements",
                type: "numeric(6,1)",
                precision: 6,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "HeightMeasurement_HeightCentimetres",
                table: "Measurements",
                type: "numeric(6,1)",
                precision: 6,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HeightMeasurement_IsMeasuredLyingDown",
                table: "Measurements",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HeightMethod",
                table: "Measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NumberOfMeasurements",
                table: "Measurements",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScaleType",
                table: "Measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TemperatureMeasurement_Method",
                table: "Measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WasCooperative",
                table: "Measurements",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeightMeasurement_ClothingWeightGrams",
                table: "Measurements",
                type: "numeric(6,1)",
                precision: 6,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WeightMeasurement_IsClothed",
                table: "Measurements",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WeightMeasurement_ScaleType",
                table: "Measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeightMeasurement_WeightGrams",
                table: "Measurements",
                type: "numeric(8,1)",
                precision: 8,
                scale: 1,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClothingDescription",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "ClothingWeightGrams",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "HeadCircumferenceCm",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "HeightCentimetres",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "HeightMeasurement_HeightCentimetres",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "HeightMeasurement_IsMeasuredLyingDown",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "HeightMethod",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "NumberOfMeasurements",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "ScaleType",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "TemperatureMeasurement_Method",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "WasCooperative",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "WeightMeasurement_ClothingWeightGrams",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "WeightMeasurement_IsClothed",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "WeightMeasurement_ScaleType",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "WeightMeasurement_WeightGrams",
                table: "Measurements");

            migrationBuilder.AlterColumn<decimal>(
                name: "WeightGrams",
                table: "Measurements",
                type: "numeric(8,2)",
                precision: 8,
                scale: 2,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(8,1)",
                oldPrecision: 8,
                oldScale: 1,
                oldNullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "HeightCentimeters",
                table: "Measurements",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: true);
        }
    }
}
