using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy doesn't say which imports were cut off, and then none is linked again by itself, as before")]
public partial class _20261228234348_ImportsLeftUnlinked : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "link_due",
            table: "imports",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "link_tries",
            table: "imports",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "link_due",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "link_tries",
            table: "imports");
    }
}
