using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102052928_Recovery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "about",
            schema: "accounts",
            table: "one_time_codes",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "made_by",
            schema: "accounts",
            table: "one_time_codes",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "needs_codes",
            schema: "accounts",
            table: "accounts",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<short>(
            name: "password_says",
            schema: "accounts",
            table: "accounts",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.CreateTable(
            name: "attempts",
            schema: "accounts",
            columns: table => new
            {
                hash = table.Column<byte[]>(type: "bytea", nullable: false),
                wrong = table.Column<int>(type: "integer", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_attempts", x => x.hash);
            });

        migrationBuilder.CreateIndex(
            name: "IX_attempts_ends_at",
            schema: "accounts",
            table: "attempts",
            column: "ends_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "attempts",
            schema: "accounts");

        migrationBuilder.DropColumn(
            name: "about",
            schema: "accounts",
            table: "one_time_codes");

        migrationBuilder.DropColumn(
            name: "made_by",
            schema: "accounts",
            table: "one_time_codes");

        migrationBuilder.DropColumn(
            name: "needs_codes",
            schema: "accounts",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "password_says",
            schema: "accounts",
            table: "accounts");
    }
}
