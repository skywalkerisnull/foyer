using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>
/// Takes away what <see cref="_20261228190844_KeepTheVersionBefore"/> was for: the version from before there were several children. Going back that far is
/// ruled out, as every version since has the children. The version right before this one never reads or writes any of it, so it still runs on these tables.
/// Nothing that's only here goes: a medicine's "IsActive" is each child's "Given", and the two settings are the child's own columns.
/// </summary>
public partial class _20261229213520_DropTheVersionBefore : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in (string[])["FeedingEntries", "Measurements", "SleepSessions", "SolidFoodLogs", "MealLogs", "FoodReactions", "FoodPlans", "MedicationDoses", "Events", "ChatConversations", "ChartInsights"])
            migrationBuilder.Sql($"""DROP TRIGGER is_the_only_childs ON "{table}";""");
        migrationBuilder.Sql("""
            DROP TRIGGER medicine_to_given ON "Medicines";
            DROP TRIGGER given_to_medicine ON "MedicinesForBabies";
            DROP TRIGGER settings_to_child ON "AppSettings";
            DROP TRIGGER child_to_settings ON "Babies";
            DROP FUNCTION medicine_to_given(), given_to_medicine(), settings_to_child(), child_to_settings(), profile_of("Babies"), is_the_only_childs(), one_child();
            ALTER TABLE "Medicines" DROP COLUMN "IsActive";
            -- A profile that couldn't be read is kept under another name (AddBabies), and stays.
            DELETE FROM "AppSettings" WHERE "Key" IN ('BabyProfile', 'FormulaSettings') AND EXISTS (SELECT 1 FROM "Babies");
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("The version before runs on these tables as they are: leave them.");
}
