using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20270101085658_ShopToday : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "shopping_began",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shopping_began", x => x.id);
            });

        // What was ticked until now goes on holding for what's planned now.
        migrationBuilder.InsertData(table: "shopping_began", column: "id", value: 1);

        migrationBuilder.CreateTable(
            name: "shopping_got",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                press = table.Column<Guid>(type: "uuid", nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                ingredient = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                early = table.Column<bool>(type: "boolean", nullable: false),
                unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                quantity = table.Column<decimal>(type: "numeric", nullable: false),
                needed = table.Column<bool>(type: "boolean", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                from_start = table.Column<int>(type: "integer", nullable: true),
                cleared_by = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shopping_got", x => x.id);
                table.CheckConstraint("ck_shopping_got_quantity", "quantity >= 0");
                table.ForeignKey(
                    name: "FK_shopping_got_meal_entries_entry_id",
                    column: x => x.entry_id,
                    principalTable: "meal_entries",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "shopping_home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ingredient = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                from_date = table.Column<DateOnly>(type: "date", nullable: false),
                until_date = table.Column<DateOnly>(type: "date", nullable: false),
                answer = table.Column<short>(type: "smallint", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                from_start = table.Column<int>(type: "integer", nullable: true),
                cleared_by = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shopping_home", x => x.id);
                table.CheckConstraint("ck_shopping_home_answer", "answer BETWEEN 0 AND 2 AND from_date <= until_date");
            });

        migrationBuilder.CreateTable(
            name: "shopping_sends",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                press = table.Column<Guid>(type: "uuid", nullable: false),
                sent_to = table.Column<short>(type: "smallint", nullable: false),
                again = table.Column<bool>(type: "boolean", nullable: false),
                stockcode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shopping_sends", x => x.id);
                table.CheckConstraint("ck_shopping_sends_quantity", "quantity > 0");
            });

        migrationBuilder.CreateTable(
            name: "shopping_starts",
            columns: table => new
            {
                number = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                kind = table.Column<short>(type: "smallint", nullable: false),
                week_start = table.Column<DateOnly>(type: "date", nullable: true),
                via = table.Column<short>(type: "smallint", nullable: true),
                count = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                undone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                undone_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shopping_starts", x => x.number);
                table.CheckConstraint("ck_shopping_starts_kind", "kind BETWEEN 1 AND 4 AND (via IS NULL OR via BETWEEN 1 AND 2)");
            });

        migrationBuilder.CreateTable(
            name: "shopping_send_shares",
            columns: table => new
            {
                send_id = table.Column<long>(type: "bigint", nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                ingredient = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                early = table.Column<bool>(type: "boolean", nullable: false),
                unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                quantity = table.Column<decimal>(type: "numeric", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shopping_send_shares", x => new { x.send_id, x.entry_id, x.ingredient, x.early, x.unit });
                table.ForeignKey(
                    name: "FK_shopping_send_shares_shopping_sends_send_id",
                    column: x => x.send_id,
                    principalTable: "shopping_sends",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_shopping_got_entry_id_ingredient",
            table: "shopping_got",
            columns: new[] { "entry_id", "ingredient" });

        migrationBuilder.CreateIndex(
            name: "IX_shopping_got_press",
            table: "shopping_got",
            column: "press");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_home_until_date",
            table: "shopping_home",
            column: "until_date");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_send_shares_entry_id",
            table: "shopping_send_shares",
            column: "entry_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_sends_press",
            table: "shopping_sends",
            column: "press");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "shopping_began");

        migrationBuilder.DropTable(
            name: "shopping_got");

        migrationBuilder.DropTable(
            name: "shopping_home");

        migrationBuilder.DropTable(
            name: "shopping_send_shares");

        migrationBuilder.DropTable(
            name: "shopping_starts");

        migrationBuilder.DropTable(
            name: "shopping_sends");
    }
}
