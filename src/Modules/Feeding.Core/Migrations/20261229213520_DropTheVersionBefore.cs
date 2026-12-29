using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>
/// Takes away what <see cref="_20261228190844_KeepTheVersionBefore"/> was for: the version from before there were several children. Going back that far is
/// ruled out, as every version since has the children. The version right before this one never reads or writes any of it, so it still runs on these tables.
/// Nothing that's only here goes. The two settings hold a little that a child has no column for, so they stay under other names, which nothing reads. While
/// there's only ever been one child, a medicine's "IsActive" is their "Given": were the two to differ, it stops before anything is changed. From the second
/// child on they part in ordinary use, and "IsActive" is what it was then: that's kept beside the settings, and nothing stops.
/// </summary>
public partial class _20261229213520_DropTheVersionBefore : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Nobody changes one between the look and the drop. A child without a row for a medicine is one nobody has said has it, which is read as not given.
        // How many and no more is said, as this is written to the log. A child who's been deleted counts, as in MedicineGrpcService.OnlyOneAsync.
        migrationBuilder.Sql("""
            LOCK TABLE "Babies", "Medicines", "MedicinesForBabies", "AppSettings" IN ACCESS EXCLUSIVE MODE;
            DO $$
            DECLARE differ int;
            BEGIN
                IF one_child() THEN
                    SELECT count(*) INTO differ FROM "Medicines" m CROSS JOIN "Babies" b LEFT JOIN "MedicinesForBabies" f ON f."MedicineId" = m."Id" AND f."BabyId" = b."Id"
                    WHERE m."IsActive" <> coalesce(f."Given", false);
                    IF differ > 0 THEN
                        RAISE EXCEPTION 'Whether a medicine is given is kept in two places, and they differ for %. Nothing was changed.', differ USING ERRCODE = 'integrity_constraint_violation';
                    END IF;
                ELSE
                    -- By the medicine's number.
                    INSERT INTO "AppSettings" ("Key", "Value", "CreatedAt", "UpdatedAt")
                    SELECT 'Medicines.IsActive.before', jsonb_object_agg("Id"::text, "IsActive")::text, now(), now() FROM "Medicines" HAVING count(*) > 0;
                END IF;
            END $$;
            """);
        foreach (var table in (string[])["FeedingEntries", "Measurements", "SleepSessions", "SolidFoodLogs", "MealLogs", "FoodReactions", "FoodPlans", "MedicationDoses", "Events", "ChatConversations", "ChartInsights"])
            migrationBuilder.Sql($"""DROP TRIGGER is_the_only_childs ON "{table}";""");
        migrationBuilder.Sql("""
            DROP TRIGGER medicine_to_given ON "Medicines";
            DROP TRIGGER given_to_medicine ON "MedicinesForBabies";
            DROP TRIGGER settings_to_child ON "AppSettings";
            DROP TRIGGER child_to_settings ON "Babies";
            DROP FUNCTION medicine_to_given(), given_to_medicine(), settings_to_child(), child_to_settings(), profile_of("Babies"), is_the_only_childs(), one_child();
            ALTER TABLE "Medicines" DROP COLUMN "IsActive";
            -- As they were, and when: not under the names that say a profile couldn't be read (AddBabies).
            UPDATE "AppSettings" SET "Key" = "Key" || '.before' WHERE "Key" IN ('BabyProfile', 'FormulaSettings');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("The version before runs on these tables as they are: leave them.");
}
