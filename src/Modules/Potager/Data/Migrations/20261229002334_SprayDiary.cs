using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <inheritdoc />
public partial class _20261229002334_SprayDiary : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_spray_products_name_key",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropCheckConstraint(
            name: "ck_job_ticks_kind",
            schema: "potager",
            table: "job_ticks");

        migrationBuilder.AddColumn<bool>(
            name: "put_away",
            schema: "potager",
            table: "spray_products",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<short>(
            name: "reapply_days",
            schema: "potager",
            table: "spray_products",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<short>(
            name: "withholding_days",
            schema: "potager",
            table: "spray_products",
            type: "smallint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "spray_waits",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: true),
                subject = table.Column<string>(type: "text", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_spray_waits", x => x.id);
                table.ForeignKey(
                    name: "FK_spray_waits_spray_products_product_id",
                    column: x => x.product_id,
                    principalSchema: "potager",
                    principalTable: "spray_products",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "sprays",
            schema: "potager",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                sprayed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                withholding_days = table.Column<short>(type: "smallint", nullable: true),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                sprayed_by = table.Column<Guid>(type: "uuid", nullable: true),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sprays", x => x.id);
                table.CheckConstraint("ck_sprays_withholding", "withholding_days BETWEEN 0 AND 365");
                table.ForeignKey(
                    name: "FK_sprays_people_sprayed_by",
                    column: x => x.sprayed_by,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_sprays_spray_products_product_id",
                    column: x => x.product_id,
                    principalSchema: "potager",
                    principalTable: "spray_products",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "spray_beds",
            schema: "potager",
            columns: table => new
            {
                spray_id = table.Column<Guid>(type: "uuid", nullable: false),
                bed_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_spray_beds", x => new { x.spray_id, x.bed_id });
                table.ForeignKey(
                    name: "FK_spray_beds_beds_bed_id",
                    column: x => x.bed_id,
                    principalSchema: "potager",
                    principalTable: "beds",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_spray_beds_sprays_spray_id",
                    column: x => x.spray_id,
                    principalSchema: "potager",
                    principalTable: "sprays",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "spray_plantings",
            schema: "potager",
            columns: table => new
            {
                spray_id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_spray_plantings", x => new { x.spray_id, x.planting_id });
                table.ForeignKey(
                    name: "FK_spray_plantings_plantings_planting_id",
                    column: x => x.planting_id,
                    principalSchema: "potager",
                    principalTable: "plantings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_spray_plantings_sprays_spray_id",
                    column: x => x.spray_id,
                    principalSchema: "potager",
                    principalTable: "sprays",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_spray_products_name_key",
            schema: "potager",
            table: "spray_products",
            column: "name_key",
            unique: true,
            filter: "NOT put_away");

        migrationBuilder.AddCheckConstraint(
            name: "ck_spray_products_reapply",
            schema: "potager",
            table: "spray_products",
            sql: "reapply_days BETWEEN 1 AND 365");

        migrationBuilder.AddCheckConstraint(
            name: "ck_spray_products_withholding",
            schema: "potager",
            table: "spray_products",
            sql: "withholding_days BETWEEN 0 AND 365");

        migrationBuilder.AddCheckConstraint(
            name: "ck_job_ticks_kind",
            schema: "potager",
            table: "job_ticks",
            sql: "kind BETWEEN 1 AND 4 OR kind = 7");

        migrationBuilder.CreateIndex(
            name: "IX_spray_beds_bed_id",
            schema: "potager",
            table: "spray_beds",
            column: "bed_id");

        migrationBuilder.CreateIndex(
            name: "IX_spray_plantings_planting_id",
            schema: "potager",
            table: "spray_plantings",
            column: "planting_id");

        migrationBuilder.CreateIndex(
            name: "IX_spray_waits_product_id",
            schema: "potager",
            table: "spray_waits",
            column: "product_id");

        migrationBuilder.CreateIndex(
            name: "IX_spray_waits_subject_product_id",
            schema: "potager",
            table: "spray_waits",
            columns: new[] { "subject", "product_id" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "IX_sprays_product_id",
            schema: "potager",
            table: "sprays",
            column: "product_id");

        migrationBuilder.CreateIndex(
            name: "IX_sprays_sprayed_at",
            schema: "potager",
            table: "sprays",
            column: "sprayed_at");

        migrationBuilder.CreateIndex(
            name: "IX_sprays_sprayed_by",
            schema: "potager",
            table: "sprays",
            column: "sprayed_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "spray_beds",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "spray_plantings",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "spray_waits",
            schema: "potager");

        migrationBuilder.DropTable(
            name: "sprays",
            schema: "potager");

        migrationBuilder.DropIndex(
            name: "IX_spray_products_name_key",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropCheckConstraint(
            name: "ck_spray_products_reapply",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropCheckConstraint(
            name: "ck_spray_products_withholding",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropCheckConstraint(
            name: "ck_job_ticks_kind",
            schema: "potager",
            table: "job_ticks");

        migrationBuilder.DropColumn(
            name: "put_away",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropColumn(
            name: "reapply_days",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.DropColumn(
            name: "withholding_days",
            schema: "potager",
            table: "spray_products");

        migrationBuilder.CreateIndex(
            name: "IX_spray_products_name_key",
            schema: "potager",
            table: "spray_products",
            column: "name_key",
            unique: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_job_ticks_kind",
            schema: "potager",
            table: "job_ticks",
            sql: "kind BETWEEN 1 AND 4");
    }
}
