using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225120542_AddForecastItemLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Nothing checked these ids until now, so one may name no item. Such a row was never used.
        migrationBuilder.Sql("DELETE FROM pay_details d WHERE NOT EXISTS (SELECT 1 FROM recurring_items i WHERE i.id = d.recurring_item_id);");
        migrationBuilder.Sql("DELETE FROM rental_flows f WHERE NOT EXISTS (SELECT 1 FROM recurring_items i WHERE i.id = f.recurring_item_id);");

        migrationBuilder.AddForeignKey(
            name: "FK_pay_details_recurring_items_recurring_item_id",
            table: "pay_details",
            column: "recurring_item_id",
            principalTable: "recurring_items",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_rental_flows_recurring_items_recurring_item_id",
            table: "rental_flows",
            column: "recurring_item_id",
            principalTable: "recurring_items",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_pay_details_recurring_items_recurring_item_id",
            table: "pay_details");

        migrationBuilder.DropForeignKey(
            name: "FK_rental_flows_recurring_items_recurring_item_id",
            table: "rental_flows");
    }
}
