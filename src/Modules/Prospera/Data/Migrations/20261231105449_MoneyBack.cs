using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "nobody had said of anything in a copy from before that it is money back, and each column says that by itself")]
public partial class _20261231105449_MoneyBack : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "money_back",
            table: "transactions",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "None");

        migrationBuilder.AddColumn<string>(
            name: "money_back",
            table: "category_rules",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "None");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "money_back",
            table: "transactions");

        migrationBuilder.DropColumn(
            name: "money_back",
            table: "category_rules");
    }
}
