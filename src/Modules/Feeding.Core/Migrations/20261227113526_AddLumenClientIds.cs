using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <inheritdoc />
public partial class _20261227113526_AddLumenClientIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "ChatMessages",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "DraftConfirmedAt",
            table: "ChatMessages",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DraftConfirmedBy",
            table: "ChatMessages",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DraftOutcome",
            table: "ChatMessages",
            type: "text",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_ChatMessages_ClientId",
            table: "ChatMessages",
            column: "ClientId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ChatMessages_ClientId",
            table: "ChatMessages");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "ChatMessages");

        migrationBuilder.DropColumn(
            name: "DraftConfirmedAt",
            table: "ChatMessages");

        migrationBuilder.DropColumn(
            name: "DraftConfirmedBy",
            table: "ChatMessages");

        migrationBuilder.DropColumn(
            name: "DraftOutcome",
            table: "ChatMessages");
    }
}
