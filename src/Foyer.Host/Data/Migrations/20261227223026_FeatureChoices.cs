using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227223026_FeatureChoices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "feature_choices",
            schema: "home",
            columns: table => new
            {
                feature = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                subject = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                on_ = table.Column<bool>(type: "boolean", nullable: false),
                changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_feature_choices", x => new { x.feature, x.subject });
                table.ForeignKey(
                    name: "FK_feature_choices_people_changed_by",
                    column: x => x.changed_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_feature_choices_changed_by",
            schema: "home",
            table: "feature_choices",
            column: "changed_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "feature_choices",
            schema: "home");
    }
}
