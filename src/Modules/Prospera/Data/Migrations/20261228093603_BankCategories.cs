using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "What it adds is right when empty: no words answered, and imports confirmed one at a time.")]
public partial class _20261228093603_BankCategories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "batch_id",
            table: "imports",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "made_account",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "bank_categories",
            columns: table => new
            {
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bank_categories", x => x.name);
                table.ForeignKey(
                    name: "FK_bank_categories_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_bank_categories_category_id",
            table: "bank_categories",
            column: "category_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "bank_categories");

        migrationBuilder.DropColumn(
            name: "batch_id",
            table: "imports");

        migrationBuilder.DropColumn(
            name: "made_account",
            table: "imports");
    }
}
