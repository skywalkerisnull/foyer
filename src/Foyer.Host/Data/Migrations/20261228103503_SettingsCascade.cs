using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261228103503_SettingsCascade : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "setting_changes",
            schema: "home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                setting = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                level = table.Column<short>(type: "smallint", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                subject = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                value_before = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                least = table.Column<int>(type: "integer", nullable: true),
                most = table.Column<int>(type: "integer", nullable: true),
                choices = table.Column<string[]>(type: "text[]", nullable: true),
                locked = table.Column<bool>(type: "boolean", nullable: false),
                changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_setting_changes", x => x.id);
                table.ForeignKey(
                    name: "FK_setting_changes_people_changed_by",
                    column: x => x.changed_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_setting_changes_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "setting_values",
            schema: "home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                setting = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                level = table.Column<short>(type: "smallint", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                subject = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                least = table.Column<int>(type: "integer", nullable: true),
                most = table.Column<int>(type: "integer", nullable: true),
                choices = table.Column<string[]>(type: "text[]", nullable: true),
                locked = table.Column<bool>(type: "boolean", nullable: false),
                said_on = table.Column<bool>(type: "boolean", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_setting_values", x => x.id);
                table.ForeignKey(
                    name: "FK_setting_values_people_changed_by",
                    column: x => x.changed_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_setting_values_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "settings_version",
            schema: "home",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                began = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_settings_version", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_setting_changes_changed_by",
            schema: "home",
            table: "setting_changes",
            column: "changed_by");

        migrationBuilder.CreateIndex(
            name: "IX_setting_changes_person_id",
            schema: "home",
            table: "setting_changes",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_setting_changes_setting_at",
            schema: "home",
            table: "setting_changes",
            columns: new[] { "setting", "at" });

        migrationBuilder.CreateIndex(
            name: "IX_setting_values_changed_by",
            schema: "home",
            table: "setting_values",
            column: "changed_by");

        migrationBuilder.CreateIndex(
            name: "IX_setting_values_person_id",
            schema: "home",
            table: "setting_values",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_setting_values_setting_level_person_id_subject",
            schema: "home",
            table: "setting_values",
            columns: new[] { "setting", "level", "person_id", "subject" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "IX_setting_values_version",
            schema: "home",
            table: "setting_values",
            column: "version");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "setting_changes",
            schema: "home");

        migrationBuilder.DropTable(
            name: "setting_values",
            schema: "home");

        migrationBuilder.DropTable(
            name: "settings_version",
            schema: "home");
    }
}
