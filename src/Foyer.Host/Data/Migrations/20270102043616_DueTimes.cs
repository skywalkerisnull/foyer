using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270102043616_DueTimes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "used_at",
            schema: "home",
            table: "households",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "due",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: true),
                part = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                job = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                tidy = table.Column<bool>(type: "boolean", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                taken_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                turn = table.Column<long>(type: "bigint", nullable: false),
                failures = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_due", x => x.id);
                table.ForeignKey(
                    name: "FK_due_households_household_id",
                    column: x => x.household_id,
                    principalSchema: "home",
                    principalTable: "households",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_due_at",
            schema: "home",
            table: "due",
            column: "at");

        migrationBuilder.CreateIndex(
            name: "IX_due_household_id_part_job",
            schema: "home",
            table: "due",
            columns: new[] { "household_id", "part", "job" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "due",
            schema: "home");

        migrationBuilder.DropColumn(
            name: "used_at",
            schema: "home",
            table: "households");
    }
}
