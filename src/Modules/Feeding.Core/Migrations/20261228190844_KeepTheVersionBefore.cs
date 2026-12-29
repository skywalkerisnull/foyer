using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>
/// Until there's a second child, the version from before there were several can still run on these tables, and this one again after it, with nothing
/// lost. The database sees to it, whichever is running: a record that doesn't say whose it is is the only child's, and what each version keeps in a
/// place of its own is kept in step. From the second child on, the version before is refused rather than writing down the wrong one's.
/// A later migration takes all of it away, with "Medicines"."IsActive" and the two settings.
/// </summary>
public partial class _20261228190844_KeepTheVersionBefore : Migration
{
    private static readonly string[] Theirs = ["FeedingEntries", "Measurements", "SleepSessions", "SolidFoodLogs", "MealLogs", "FoodReactions", "FoodPlans", "MedicationDoses", "Events", "ChatConversations", "ChartInsights"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // One who's been deleted counts too: there may be records of theirs.
        migrationBuilder.Sql("""
            CREATE FUNCTION one_child() RETURNS boolean LANGUAGE sql STABLE SET search_path FROM CURRENT AS $$ SELECT count(*) = 1 FROM "Babies" $$;

            CREATE FUNCTION is_the_only_childs() RETURNS trigger LANGUAGE plpgsql SET search_path FROM CURRENT AS $$
            BEGIN
                -- With more than one it stays unsaid, and the column refuses it.
                IF one_child() THEN NEW."BabyId" := (SELECT "Id" FROM "Babies"); END IF;
                RETURN NEW;
            END $$;
            """);
        foreach (var table in Theirs)
            migrationBuilder.Sql($"""CREATE TRIGGER is_the_only_childs BEFORE INSERT ON "{table}" FOR EACH ROW WHEN (NEW."BabyId" IS NULL) EXECUTE FUNCTION is_the_only_childs();""");

        // The profile and how formula is worked out: settings then, the child's own now. Each writes only what differs, so neither sets the other off again.
        migrationBuilder.Sql("""
            CREATE FUNCTION profile_of(b "Babies") RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
                SELECT jsonb_build_object('Name', b."Name", 'DateOfBirth', to_char(b."BirthDate", 'YYYY-MM-DD'), 'Sex', b."Sex", 'BirthWeightGrams', b."BirthWeightGrams", 'BirthHeightCm', b."BirthLengthCm", 'Notes', b."Notes")
            $$;

            CREATE FUNCTION child_to_settings() RETURNS trigger LANGUAGE plpgsql SET search_path FROM CURRENT AS $$
            DECLARE was jsonb;
            BEGIN
                IF NOT one_child() THEN RETURN NULL; END IF;
                BEGIN
                    SELECT nullif(btrim("Value", E' \t\r\n'), '')::jsonb INTO was FROM "AppSettings" WHERE "Key" = 'BabyProfile';
                    IF jsonb_typeof(was) <> 'object' THEN was := NULL; END IF;
                EXCEPTION WHEN data_exception THEN
                    was := NULL;
                END;
                -- What the version before has besides, such as the initial, stays.
                IF (was IS NOT NULL OR profile_of(NEW) <> '{"Name": "", "DateOfBirth": null, "Sex": "unspecified", "BirthWeightGrams": null, "BirthHeightCm": null, "Notes": ""}') AND NOT coalesce(was @> profile_of(NEW), false) THEN
                    was := coalesce(was, '{}') || profile_of(NEW) || jsonb_build_object('Initial', upper(left(NEW."Name", 1)));
                    INSERT INTO "AppSettings" ("Key", "Value", "CreatedAt", "UpdatedAt") VALUES ('BabyProfile', was::text, now(), now())
                    ON CONFLICT ("Key") DO UPDATE SET "Value" = excluded."Value", "UpdatedAt" = greatest(excluded."UpdatedAt", "AppSettings"."UpdatedAt" + interval '1 microsecond');
                END IF;
                IF NEW."FormulaSettings" IS NOT NULL THEN
                    INSERT INTO "AppSettings" ("Key", "Value", "CreatedAt", "UpdatedAt") VALUES ('FormulaSettings', NEW."FormulaSettings", now(), now())
                    ON CONFLICT ("Key") DO UPDATE SET "Value" = excluded."Value", "UpdatedAt" = greatest(excluded."UpdatedAt", "AppSettings"."UpdatedAt" + interval '1 microsecond') WHERE "AppSettings"."Value" <> excluded."Value";
                END IF;
                RETURN NULL;
            END $$;
            CREATE TRIGGER child_to_settings AFTER INSERT OR UPDATE ON "Babies" FOR EACH ROW EXECUTE FUNCTION child_to_settings();

            CREATE FUNCTION settings_to_child() RETURNS trigger LANGUAGE plpgsql SET search_path FROM CURRENT AS $$
            DECLARE p jsonb;
            BEGIN
                IF NOT one_child() THEN RAISE EXCEPTION 'There is more than one child now, and this version of Feeding knows only one.' USING ERRCODE = 'integrity_constraint_violation'; END IF;
                IF NEW."Key" = 'FormulaSettings' THEN
                    UPDATE "Babies" SET "FormulaSettings" = NEW."Value", "UpdatedAt" = NEW."UpdatedAt" WHERE "FormulaSettings" IS DISTINCT FROM NEW."Value";
                    RETURN NULL;
                END IF;
                p := NEW."Value"::jsonb;
                UPDATE "Babies" b SET "Name" = coalesce(p ->> 'Name', ''), "BirthDate" = (p ->> 'DateOfBirth')::date, "Sex" = coalesce(p ->> 'Sex', 'unspecified'), "BirthWeightGrams" = (p ->> 'BirthWeightGrams')::numeric,
                    "BirthLengthCm" = (p ->> 'BirthHeightCm')::numeric, "Notes" = coalesce(p ->> 'Notes', ''), "UpdatedAt" = NEW."UpdatedAt"
                WHERE NOT p @> profile_of(b);
                RETURN NULL;
            END $$;
            CREATE TRIGGER settings_to_child AFTER INSERT OR UPDATE OF "Value" ON "AppSettings" FOR EACH ROW WHEN (NEW."Key" IN ('BabyProfile', 'FormulaSettings')) EXECUTE FUNCTION settings_to_child();
            """);

        // Whether a medicine is given: the household's then, the child's now. This version never writes the old column itself. One it adds comes with its row a moment later, so what's missing is only seen to at the end.
        migrationBuilder.Sql("""
            CREATE FUNCTION given_to_medicine() RETURNS trigger LANGUAGE plpgsql SET search_path FROM CURRENT AS $$
            BEGIN
                IF one_child() THEN UPDATE "Medicines" SET "IsActive" = NEW."Given" WHERE "Id" = NEW."MedicineId" AND "IsActive" <> NEW."Given"; END IF;
                RETURN NULL;
            END $$;
            CREATE TRIGGER given_to_medicine AFTER INSERT OR UPDATE OF "Given" ON "MedicinesForBabies" FOR EACH ROW EXECUTE FUNCTION given_to_medicine();

            CREATE FUNCTION medicine_to_given() RETURNS trigger LANGUAGE plpgsql SET search_path FROM CURRENT AS $$
            BEGIN
                IF NOT one_child() THEN
                    -- Added, it's nobody's till someone says so. Stopped for everyone at once, it might be the wrong one's.
                    IF TG_OP = 'UPDATE' THEN RAISE EXCEPTION 'There is more than one child now, and this version of Feeding knows only one.' USING ERRCODE = 'integrity_constraint_violation'; END IF;
                    RETURN NULL;
                END IF;
                INSERT INTO "MedicinesForBabies" ("BabyId", "MedicineId", "Given", "CreatedAt") SELECT b."Id", m."Id", m."IsActive", coalesce(m."UpdatedAt", m."CreatedAt") FROM "Medicines" m, "Babies" b WHERE m."Id" = NEW."Id"
                ON CONFLICT ("BabyId", "MedicineId") DO UPDATE SET "Given" = excluded."Given", "UpdatedAt" = now() WHERE "MedicinesForBabies"."Given" <> excluded."Given";
                RETURN NULL;
            END $$;
            CREATE CONSTRAINT TRIGGER medicine_to_given AFTER INSERT OR UPDATE OF "IsActive" ON "Medicines" DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION medicine_to_given();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in Theirs) migrationBuilder.Sql($"""DROP TRIGGER is_the_only_childs ON "{table}";""");
        migrationBuilder.Sql("""
            DROP TRIGGER medicine_to_given ON "Medicines";
            DROP TRIGGER given_to_medicine ON "MedicinesForBabies";
            DROP TRIGGER settings_to_child ON "AppSettings";
            DROP TRIGGER child_to_settings ON "Babies";
            DROP FUNCTION medicine_to_given(), given_to_medicine(), settings_to_child(), child_to_settings(), profile_of("Babies"), is_the_only_childs(), one_child();
            """);
    }
}
