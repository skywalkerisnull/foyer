using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <summary>Step 6b of keeping homes apart: who was told and who is waiting, by person. <see cref="SignInRows"/> fills it in from the sign-ins beside it, which stay for the version before until step 14.</summary>
public partial class _20270102060653_ByPerson : Migration
{
    private static readonly string[] Tables = ["fill_notices", "frost_nights", "sow_notices", "spray_waits"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // They have the home already. This takes the tables, and the people they'll point at, all at once: what follows would take them one by one, and could wait for a save that waits for it.
        migrationBuilder.AddTheHome(PotagerDbContext.Schema, Tables);

        migrationBuilder.AddColumn<Guid>(
            name: "person_id",
            schema: "potager",
            table: "spray_waits",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "person_id",
            schema: "potager",
            table: "sow_notices",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "person_id",
            schema: "potager",
            table: "frost_nights",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "person_id",
            schema: "potager",
            table: "fill_notices",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_spray_waits_person_id",
            schema: "potager",
            table: "spray_waits",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_sow_notices_person_id",
            schema: "potager",
            table: "sow_notices",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_sow_notices_plant_id_person_id_from_on_last_weeks",
            schema: "potager",
            table: "sow_notices",
            columns: new[] { "plant_id", "person_id", "from_on", "last_weeks" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_frost_nights_night_person_id",
            schema: "potager",
            table: "frost_nights",
            columns: new[] { "night", "person_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_frost_nights_person_id",
            schema: "potager",
            table: "frost_nights",
            column: "person_id");

        migrationBuilder.CreateIndex(
            name: "IX_fill_notices_fill_id_person_id_empty",
            schema: "potager",
            table: "fill_notices",
            columns: new[] { "fill_id", "person_id", "empty" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_fill_notices_person_id",
            schema: "potager",
            table: "fill_notices",
            column: "person_id");

        migrationBuilder.AddForeignKey(
            name: "FK_fill_notices_people_person_id",
            schema: "potager",
            table: "fill_notices",
            column: "person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_frost_nights_people_person_id",
            schema: "potager",
            table: "frost_nights",
            column: "person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_sow_notices_people_person_id",
            schema: "potager",
            table: "sow_notices",
            column: "person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_spray_waits_people_person_id",
            schema: "potager",
            table: "spray_waits",
            column: "person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        // The new keys with the home in them. All in one, unlike the tables' own three: there's nobody in the column yet and never many rows, so it takes no time.
        migrationBuilder.AddTheHome(PotagerDbContext.Schema, Tables);
        migrationBuilder.CheckTheHome(PotagerDbContext.Schema, Tables);
        migrationBuilder.IndexTheHome(PotagerDbContext.Schema, Tables);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // All at once again. The keys with the home go with the column.
        migrationBuilder.AddTheHome(PotagerDbContext.Schema, Tables);

        migrationBuilder.DropForeignKey(
            name: "FK_fill_notices_people_person_id",
            schema: "potager",
            table: "fill_notices");

        migrationBuilder.DropForeignKey(
            name: "FK_frost_nights_people_person_id",
            schema: "potager",
            table: "frost_nights");

        migrationBuilder.DropForeignKey(
            name: "FK_sow_notices_people_person_id",
            schema: "potager",
            table: "sow_notices");

        migrationBuilder.DropForeignKey(
            name: "FK_spray_waits_people_person_id",
            schema: "potager",
            table: "spray_waits");

        migrationBuilder.DropIndex(
            name: "IX_spray_waits_person_id",
            schema: "potager",
            table: "spray_waits");

        migrationBuilder.DropIndex(
            name: "IX_sow_notices_person_id",
            schema: "potager",
            table: "sow_notices");

        migrationBuilder.DropIndex(
            name: "IX_sow_notices_plant_id_person_id_from_on_last_weeks",
            schema: "potager",
            table: "sow_notices");

        migrationBuilder.DropIndex(
            name: "IX_frost_nights_night_person_id",
            schema: "potager",
            table: "frost_nights");

        migrationBuilder.DropIndex(
            name: "IX_frost_nights_person_id",
            schema: "potager",
            table: "frost_nights");

        migrationBuilder.DropIndex(
            name: "IX_fill_notices_fill_id_person_id_empty",
            schema: "potager",
            table: "fill_notices");

        migrationBuilder.DropIndex(
            name: "IX_fill_notices_person_id",
            schema: "potager",
            table: "fill_notices");

        migrationBuilder.DropColumn(
            name: "person_id",
            schema: "potager",
            table: "spray_waits");

        migrationBuilder.DropColumn(
            name: "person_id",
            schema: "potager",
            table: "sow_notices");

        migrationBuilder.DropColumn(
            name: "person_id",
            schema: "potager",
            table: "frost_nights");

        migrationBuilder.DropColumn(
            name: "person_id",
            schema: "potager",
            table: "fill_notices");
    }
}
