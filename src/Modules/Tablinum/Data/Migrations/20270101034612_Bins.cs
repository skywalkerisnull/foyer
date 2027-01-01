using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <inheritdoc />
public partial class _20270101034612_Bins : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "bin_holidays",
            schema: "tablinum",
            columns: table => new
            {
                day = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bin_holidays", x => x.day);
            });

        migrationBuilder.CreateTable(
            name: "bin_turns",
            schema: "tablinum",
            columns: table => new
            {
                place = table.Column<int>(type: "integer", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                since = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bin_turns", x => x.place);
            });

        migrationBuilder.CreateTable(
            name: "bins",
            schema: "tablinum",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                holds = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                lid = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                body = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                count = table.Column<int>(type: "integer", nullable: false),
                yes = table.Column<List<string>>(type: "text[]", nullable: false),
                no = table.Column<List<string>>(type: "text[]", nullable: false),
                garden_waste = table.Column<bool>(type: "boolean", nullable: false),
                only_if_full = table.Column<bool>(type: "boolean", nullable: false),
                every_weeks = table.Column<int>(type: "integer", nullable: true),
                known = table.Column<DateOnly>(type: "date", nullable: true),
                on_day = table.Column<short>(type: "smallint", nullable: true),
                weekdays = table.Column<List<short>>(type: "smallint[]", nullable: false),
                dates = table.Column<List<DateOnly>>(type: "date[]", nullable: false),
                paused_from = table.Column<DateOnly>(type: "date", nullable: true),
                paused_until = table.Column<DateOnly>(type: "date", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bins", x => x.id);
                table.CheckConstraint("ck_bins_count", "count BETWEEN 1 AND 9");
                table.CheckConstraint("ck_bins_weeks", "every_weeks BETWEEN 1 AND 12 AND (every_weeks = 1 OR known IS NOT NULL)");
            });

        migrationBuilder.CreateTable(
            name: "bins_out",
            schema: "tablinum",
            columns: table => new
            {
                day = table.Column<DateOnly>(type: "date", nullable: false),
                out_by = table.Column<Guid>(type: "uuid", nullable: true),
                in_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                in_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bins_out", x => x.day);
            });

        migrationBuilder.CreateTable(
            name: "bin_changes",
            schema: "tablinum",
            columns: table => new
            {
                bin_id = table.Column<Guid>(type: "uuid", nullable: false),
                planned = table.Column<DateOnly>(type: "date", nullable: false),
                day = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bin_changes", x => new { x.bin_id, x.planned });
                table.ForeignKey(
                    name: "FK_bin_changes_bins_bin_id",
                    column: x => x.bin_id,
                    principalSchema: "tablinum",
                    principalTable: "bins",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_bin_turns_person_id",
            schema: "tablinum",
            table: "bin_turns",
            column: "person_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_bins_out_in_by",
            schema: "tablinum",
            table: "bins_out",
            column: "in_by");

        migrationBuilder.CreateIndex(
            name: "IX_bins_out_out_by",
            schema: "tablinum",
            table: "bins_out",
            column: "out_by");

        // People are Foyer's. When one goes their turn does, and bins they put out stay out.
        migrationBuilder.Sql("ALTER TABLE tablinum.bin_turns ADD CONSTRAINT fk_bin_turns_person_id FOREIGN KEY (person_id) REFERENCES home.people (id) ON DELETE CASCADE");
        foreach (var column in new[] { "out_by", "in_by" })
        {
            migrationBuilder.Sql($"ALTER TABLE tablinum.bins_out ADD CONSTRAINT fk_bins_out_{column} FOREIGN KEY ({column}) REFERENCES home.people (id) ON DELETE SET NULL");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "bin_changes",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "bin_holidays",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "bin_turns",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "bins_out",
            schema: "tablinum");

        migrationBuilder.DropTable(
            name: "bins",
            schema: "tablinum");
    }
}
