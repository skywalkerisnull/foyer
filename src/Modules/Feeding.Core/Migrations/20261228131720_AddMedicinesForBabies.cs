using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Feeding.Migrations;

/// <summary>Whether a medicine is given becomes each child's, and so do any limits of their own.</summary>
public partial class _20261228131720_AddMedicinesForBabies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MedicinesForBabies",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                BabyId = table.Column<int>(type: "integer", nullable: false),
                MedicineId = table.Column<int>(type: "integer", nullable: false),
                Given = table.Column<bool>(type: "boolean", nullable: false),
                IntervalHours = table.Column<int>(type: "integer", nullable: true),
                MaxDosesPerPeriod = table.Column<int>(type: "integer", nullable: true),
                PeriodHours = table.Column<int>(type: "integer", nullable: true),
                Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MedicinesForBabies", x => x.Id);
                table.ForeignKey(
                    name: "FK_MedicinesForBabies_Babies_BabyId",
                    column: x => x.BabyId,
                    principalTable: "Babies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MedicinesForBabies_Medicines_MedicineId",
                    column: x => x.MedicineId,
                    principalTable: "Medicines",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MedicinesForBabies_BabyId_MedicineId",
            table: "MedicinesForBabies",
            columns: new[] { "BabyId", "MedicineId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MedicinesForBabies_MedicineId",
            table: "MedicinesForBabies",
            column: "MedicineId");

        // Every child there is goes on with every medicine there was, given or stopped as it was for them all. Deleted ones too, of both: either may
        // be restored. It's dated no later than the medicine was last changed, so a page that's open meanwhile can still be saved.
        migrationBuilder.Sql("""
            INSERT INTO "MedicinesForBabies" ("BabyId", "MedicineId", "Given", "CreatedAt")
            SELECT b."Id", m."Id", m."IsActive", coalesce(m."UpdatedAt", m."CreatedAt") FROM "Babies" b CROSS JOIN "Medicines" m ORDER BY b."Id", m."Id";
            """);
        // The old column stays as it was, though nothing here reads it, so that a version with children and without this
        // still runs on these tables. One from before there were children doesn't (AddBabies): going back to that means restoring the backup from before both. A later
        // migration takes it away. The default is for medicines added from now on, which don't say. Going back to one with children loses what was said for one child
        // since: a medicine stopped by this version shows as given again, and one child's own limits and notes aren't seen, only the usual ones.
        migrationBuilder.Sql("""ALTER TABLE "Medicines" ALTER COLUMN "IsActive" SET DEFAULT true""");
    }

    /// <summary>A version with children runs on this as it is. Which child has which has nowhere to go in the old shape, so it isn't taken away.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("A version with children runs on these tables as they are. For one from before, restore the backup from before AddBabies.");
}
