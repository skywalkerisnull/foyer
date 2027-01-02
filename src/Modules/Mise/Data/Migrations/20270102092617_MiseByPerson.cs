using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <summary>
/// Step 6b of keeping homes apart, and step 5 of ADR-0014's order: which of Foyer's people each of Mise's is, and beside each sign-in Mise wrote down, Foyer's id for it. <c>PeopleByPerson</c> fills them in
/// as Foyer starts. The sign-ins stay for the version before until step 14.
/// </summary>
public partial class _20270102092617_MiseByPerson : Migration
{
    private static readonly string[] Tables =
    [
        "absences", "coles_sends", "cook_once", "meal_entries", "people", "shopped_weeks", "shopping_got", "shopping_home", "shopping_sends", "shopping_starts", "week_changes",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // They have the home already. This takes the tables, and the people they'll point at, all at once: what follows would take them one by one, and could wait for a save that waits for it.
        migrationBuilder.AddTheHome("mise", Tables);

        migrationBuilder.AddColumn<Guid>(
            name: "changed_by_person_id",
            table: "week_changes",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "by_person_id",
            table: "shopping_starts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "undone_by_person_id",
            table: "shopping_starts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "by_person_id",
            table: "shopping_sends",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "by_person_id",
            table: "shopping_home",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "by_person_id",
            table: "shopping_got",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "shopped_by_person_id",
            table: "shopped_weeks",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "person_id",
            table: "people",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "created_by_person_id",
            table: "meal_entries",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "said_by_person_id",
            table: "cook_once",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "sent_by_person_id",
            table: "coles_sends",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "created_by_person_id",
            table: "absences",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_week_changes_changed_by_person_id",
            table: "week_changes",
            column: "changed_by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_starts_by_person_id",
            table: "shopping_starts",
            column: "by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_starts_undone_by_person_id",
            table: "shopping_starts",
            column: "undone_by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_sends_by_person_id",
            table: "shopping_sends",
            column: "by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_home_by_person_id",
            table: "shopping_home",
            column: "by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopping_got_by_person_id",
            table: "shopping_got",
            column: "by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_shopped_weeks_shopped_by_person_id",
            table: "shopped_weeks",
            column: "shopped_by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_people_person_id",
            table: "people",
            column: "person_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_meal_entries_created_by_person_id",
            table: "meal_entries",
            column: "created_by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_cook_once_said_by_person_id",
            table: "cook_once",
            column: "said_by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_coles_sends_sent_by_person_id",
            table: "coles_sends",
            column: "sent_by_person_id");

        migrationBuilder.CreateIndex(
            name: "IX_absences_created_by_person_id",
            table: "absences",
            column: "created_by_person_id");

        migrationBuilder.AddForeignKey(
            name: "FK_absences_people_created_by_person_id",
            table: "absences",
            column: "created_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_coles_sends_people_sent_by_person_id",
            table: "coles_sends",
            column: "sent_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_cook_once_people_said_by_person_id",
            table: "cook_once",
            column: "said_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_meal_entries_people_created_by_person_id",
            table: "meal_entries",
            column: "created_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_people_people_person_id",
            table: "people",
            column: "person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_shopped_weeks_people_shopped_by_person_id",
            table: "shopped_weeks",
            column: "shopped_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_shopping_got_people_by_person_id",
            table: "shopping_got",
            column: "by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_shopping_home_people_by_person_id",
            table: "shopping_home",
            column: "by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_shopping_sends_people_by_person_id",
            table: "shopping_sends",
            column: "by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_shopping_starts_people_by_person_id",
            table: "shopping_starts",
            column: "by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_shopping_starts_people_undone_by_person_id",
            table: "shopping_starts",
            column: "undone_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "FK_week_changes_people_changed_by_person_id",
            table: "week_changes",
            column: "changed_by_person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        // The new keys with the home in them. All in one, unlike the tables' own three: there's nobody in the columns yet, so it takes no time.
        migrationBuilder.AddTheHome("mise", Tables);
        migrationBuilder.CheckTheHome("mise", Tables);
        migrationBuilder.IndexTheHome("mise", Tables);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // All at once again. The keys with the home go with the column.
        migrationBuilder.AddTheHome("mise", Tables);

        migrationBuilder.DropForeignKey(
            name: "FK_absences_people_created_by_person_id",
            table: "absences");

        migrationBuilder.DropForeignKey(
            name: "FK_coles_sends_people_sent_by_person_id",
            table: "coles_sends");

        migrationBuilder.DropForeignKey(
            name: "FK_cook_once_people_said_by_person_id",
            table: "cook_once");

        migrationBuilder.DropForeignKey(
            name: "FK_meal_entries_people_created_by_person_id",
            table: "meal_entries");

        migrationBuilder.DropForeignKey(
            name: "FK_people_people_person_id",
            table: "people");

        migrationBuilder.DropForeignKey(
            name: "FK_shopped_weeks_people_shopped_by_person_id",
            table: "shopped_weeks");

        migrationBuilder.DropForeignKey(
            name: "FK_shopping_got_people_by_person_id",
            table: "shopping_got");

        migrationBuilder.DropForeignKey(
            name: "FK_shopping_home_people_by_person_id",
            table: "shopping_home");

        migrationBuilder.DropForeignKey(
            name: "FK_shopping_sends_people_by_person_id",
            table: "shopping_sends");

        migrationBuilder.DropForeignKey(
            name: "FK_shopping_starts_people_by_person_id",
            table: "shopping_starts");

        migrationBuilder.DropForeignKey(
            name: "FK_shopping_starts_people_undone_by_person_id",
            table: "shopping_starts");

        migrationBuilder.DropForeignKey(
            name: "FK_week_changes_people_changed_by_person_id",
            table: "week_changes");

        migrationBuilder.DropIndex(
            name: "IX_week_changes_changed_by_person_id",
            table: "week_changes");

        migrationBuilder.DropIndex(
            name: "IX_shopping_starts_by_person_id",
            table: "shopping_starts");

        migrationBuilder.DropIndex(
            name: "IX_shopping_starts_undone_by_person_id",
            table: "shopping_starts");

        migrationBuilder.DropIndex(
            name: "IX_shopping_sends_by_person_id",
            table: "shopping_sends");

        migrationBuilder.DropIndex(
            name: "IX_shopping_home_by_person_id",
            table: "shopping_home");

        migrationBuilder.DropIndex(
            name: "IX_shopping_got_by_person_id",
            table: "shopping_got");

        migrationBuilder.DropIndex(
            name: "IX_shopped_weeks_shopped_by_person_id",
            table: "shopped_weeks");

        migrationBuilder.DropIndex(
            name: "IX_people_person_id",
            table: "people");

        migrationBuilder.DropIndex(
            name: "IX_meal_entries_created_by_person_id",
            table: "meal_entries");

        migrationBuilder.DropIndex(
            name: "IX_cook_once_said_by_person_id",
            table: "cook_once");

        migrationBuilder.DropIndex(
            name: "IX_coles_sends_sent_by_person_id",
            table: "coles_sends");

        migrationBuilder.DropIndex(
            name: "IX_absences_created_by_person_id",
            table: "absences");

        migrationBuilder.DropColumn(
            name: "changed_by_person_id",
            table: "week_changes");

        migrationBuilder.DropColumn(
            name: "by_person_id",
            table: "shopping_starts");

        migrationBuilder.DropColumn(
            name: "undone_by_person_id",
            table: "shopping_starts");

        migrationBuilder.DropColumn(
            name: "by_person_id",
            table: "shopping_sends");

        migrationBuilder.DropColumn(
            name: "by_person_id",
            table: "shopping_home");

        migrationBuilder.DropColumn(
            name: "by_person_id",
            table: "shopping_got");

        migrationBuilder.DropColumn(
            name: "shopped_by_person_id",
            table: "shopped_weeks");

        migrationBuilder.DropColumn(
            name: "person_id",
            table: "people");

        migrationBuilder.DropColumn(
            name: "created_by_person_id",
            table: "meal_entries");

        migrationBuilder.DropColumn(
            name: "said_by_person_id",
            table: "cook_once");

        migrationBuilder.DropColumn(
            name: "sent_by_person_id",
            table: "coles_sends");

        migrationBuilder.DropColumn(
            name: "created_by_person_id",
            table: "absences");
    }
}
