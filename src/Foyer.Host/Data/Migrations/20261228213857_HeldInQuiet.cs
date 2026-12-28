using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228213857_HeldInQuiet : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "held",
            schema: "home",
            table: "notifications_sent",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "item",
            schema: "home",
            table: "notifications_sent",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_notifications_sent_held",
            schema: "home",
            table: "notifications_sent",
            column: "person_id",
            filter: "held");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_notifications_sent_held",
            schema: "home",
            table: "notifications_sent");

        migrationBuilder.DropColumn(
            name: "held",
            schema: "home",
            table: "notifications_sent");

        migrationBuilder.DropColumn(
            name: "item",
            schema: "home",
            table: "notifications_sent");
    }
}
