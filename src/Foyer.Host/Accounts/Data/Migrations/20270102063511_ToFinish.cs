using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102063511_ToFinish : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "let_in_by",
            schema: "accounts",
            table: "accounts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "place_taken_from",
            schema: "accounts",
            table: "accounts",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "place_to_take",
            schema: "accounts",
            table: "accounts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "recovered_at",
            schema: "accounts",
            table: "accounts",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "let_in_by",
            schema: "accounts",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "place_taken_from",
            schema: "accounts",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "place_to_take",
            schema: "accounts",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "recovered_at",
            schema: "accounts",
            table: "accounts");
    }
}
