using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <inheritdoc />
public partial class _20261227082415_AddRecordClientIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "Measurements",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "Events",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Measurements_ClientId",
            table: "Measurements",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Events_ClientId",
            table: "Events",
            column: "ClientId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Measurements_ClientId",
            table: "Measurements");

        migrationBuilder.DropIndex(
            name: "IX_Events_ClientId",
            table: "Events");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "Measurements");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "Events");
    }
}
