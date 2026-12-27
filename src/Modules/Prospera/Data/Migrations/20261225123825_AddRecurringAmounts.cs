using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261225123825_AddRecurringAmounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "recurring_amounts",
            columns: table => new
            {
                item_id = table.Column<Guid>(type: "uuid", nullable: false),
                from_date = table.Column<DateOnly>(type: "date", nullable: false),
                amount_cents = table.Column<long>(type: "bigint", nullable: false),
                varies = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recurring_amounts", x => new { x.item_id, x.from_date });
                table.CheckConstraint("ck_recurring_amounts_amount", "amount_cents <> 0");
                table.ForeignKey(
                    name: "FK_recurring_amounts_recurring_items_item_id",
                    column: x => x.item_id,
                    principalTable: "recurring_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        // Every item keeps the amount it has, for all its dates.
        migrationBuilder.Sql("INSERT INTO recurring_amounts (item_id, from_date, amount_cents, varies) SELECT id, first_due, amount_cents, varies FROM recurring_items;");

        migrationBuilder.DropCheckConstraint(
            name: "ck_recurring_items_sign",
            table: "recurring_items");

        migrationBuilder.DropColumn(
            name: "amount_cents",
            table: "recurring_items");

        migrationBuilder.DropColumn(
            name: "varies",
            table: "recurring_items");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "recurring_amounts");

        migrationBuilder.AddColumn<long>(
            name: "amount_cents",
            table: "recurring_items",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<bool>(
            name: "varies",
            table: "recurring_items",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddCheckConstraint(
            name: "ck_recurring_items_sign",
            table: "recurring_items",
            sql: "CASE kind WHEN 'Income' THEN amount_cents > 0 WHEN 'Bill' THEN amount_cents < 0 ELSE amount_cents <> 0 END");
    }
}
