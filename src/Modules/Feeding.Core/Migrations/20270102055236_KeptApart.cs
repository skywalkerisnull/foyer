using System.Linq;
using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>
/// Step 6 of keeping homes apart (ADR-0028), for Feeding's tables: the home in each, the two that join many to many as well, and foreign keys with it beside the old, which aren't checked yet for the rows there are.
/// The rows themselves aren't touched: the home is the column's default, so the version before writes rows that are right too. The old keys go in step 14.
/// </summary>
public partial class _20270102055236_KeptApart : Migration
{
    internal const string Schema = "feeding";

    internal static readonly string[] Tables =
    [
        "AppSettings", "Babies", "ChartInsights", "ChatConversations", "ChatMessages", "EnvironmentReadings", "Events", "FeedingEntries", "FoodClassifications", "FoodPlans", "FoodReactionFoods",
        "FoodReactions", "MealComponents", "MealLogs", "Meals", "Measurements", "MedicationDoses", "Medicines", "MedicinesForBabies", "PumpSessionSegments",
        "PumpSessions", "SleepSessions", "SolidFoodClassifications", "SolidFoodHierarchy", "SolidFoodLogs", "SolidFoods",
    ];

    /// <summary>
    /// All of the tables at once, or none of them and again a moment later. Taken one by one, this would hold the children and wait for the doses while a dose being saved holds the doses and waits for its child:
    /// PostgreSQL then ends one of the two, and the dose may be the one that's lost. Nobody waits longer for this than a tenth of a second at a time. After thirty seconds it gives up, and nothing has changed.
    /// </summary>
    internal static void TakeAllAtOnce(MigrationBuilder migrationBuilder, string mode) => migrationBuilder.Sql($"""
        SET LOCAL lock_timeout = '100ms';
        DO $take$
        DECLARE until timestamptz := clock_timestamp() + interval '30 seconds';
        BEGIN
            LOOP
                BEGIN
                    LOCK TABLE {string.Join(", ", Tables.Select(t => $"{Schema}.\"{t}\""))} IN {mode} MODE;
                    EXIT;
                EXCEPTION WHEN lock_not_available THEN
                    -- What was taken is let go of by now.
                    IF clock_timestamp() > until THEN RAISE; END IF;
                    PERFORM pg_sleep(0.02);
                END;
            END LOOP;
        END $take$;
        SET LOCAL lock_timeout = DEFAULT;
        """);

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        TakeAllAtOnce(migrationBuilder, "ACCESS EXCLUSIVE");
        migrationBuilder.AddTheHome(Schema, Tables);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        TakeAllAtOnce(migrationBuilder, "ACCESS EXCLUSIVE");
        migrationBuilder.TakeTheHomeAway(Schema, Tables);
    }
}
