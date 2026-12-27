using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <inheritdoc />
public partial class _20261227064204_AddClientIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "SleepSessions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "MedicationDoses",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "UpdatedAt",
            table: "MedicationDoses",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "FeedingEntries",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SleepSessions_ClientId",
            table: "SleepSessions",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MedicationDoses_ClientId",
            table: "MedicationDoses",
            column: "ClientId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FeedingEntries_ClientId",
            table: "FeedingEntries",
            column: "ClientId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_SleepSessions_ClientId",
            table: "SleepSessions");

        migrationBuilder.DropIndex(
            name: "IX_MedicationDoses_ClientId",
            table: "MedicationDoses");

        migrationBuilder.DropIndex(
            name: "IX_FeedingEntries_ClientId",
            table: "FeedingEntries");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "SleepSessions");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "MedicationDoses");

        migrationBuilder.DropColumn(
            name: "UpdatedAt",
            table: "MedicationDoses");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "FeedingEntries");
    }
}
