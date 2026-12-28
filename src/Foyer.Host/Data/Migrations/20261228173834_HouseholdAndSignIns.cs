using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228173834_HouseholdAndSignIns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "birth_year",
            schema: "home",
            table: "people",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "never_signs_in",
            schema: "home",
            table: "people",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "households",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_households", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "sign_ins",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                issuer = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                object_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                unconfirmed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                linked_by = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sign_ins", x => x.id);
                table.ForeignKey(
                    name: "FK_sign_ins_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "memberships",
            schema: "home",
            columns: table => new
            {
                household_id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_memberships", x => new { x.household_id, x.person_id });
                table.CheckConstraint("ck_memberships_kind", "kind IN (1, 2, 3)");
                table.ForeignKey(
                    name: "FK_memberships_households_household_id",
                    column: x => x.household_id,
                    principalSchema: "home",
                    principalTable: "households",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_memberships_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_memberships_person_id",
            schema: "home",
            table: "memberships",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_sign_ins_issuer_object_id",
            schema: "home",
            table: "sign_ins",
            columns: new[] { "issuer", "object_id" },
            unique: true,
            filter: "object_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_sign_ins_issuer_subject",
            schema: "home",
            table: "sign_ins",
            columns: new[] { "issuer", "subject" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "IX_sign_ins_person_id",
            schema: "home",
            table: "sign_ins",
            column: "person_id",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "memberships",
            schema: "home");

        migrationBuilder.DropTable(
            name: "sign_ins",
            schema: "home");

        migrationBuilder.DropTable(
            name: "households",
            schema: "home");

        migrationBuilder.DropColumn(
            name: "birth_year",
            schema: "home",
            table: "people");

        migrationBuilder.DropColumn(
            name: "never_signs_in",
            schema: "home",
            table: "people");
    }
}
