using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>
/// Step 6 of keeping homes apart (ADR-0028), for Feeding's tables: the home in each, the two that join many to many as well, and foreign keys with it beside the old, which aren't checked yet for the rows there are.
/// The rows themselves aren't touched: the home is the column's default, so the version before writes rows that are right too. The old keys go in step 14.
/// </summary>
public partial class _20270102091236_KeptApart : Migration
{
    internal const string Schema = "feeding";

    internal static readonly string[] Tables =
    [
        "AppSettings", "Babies", "ChartInsights", "ChatConversations", "ChatMessages", "EnvironmentReadings", "Events", "FeedingEntries", "FoodClassifications", "FoodPlans", "FoodReactionFoods",
        "FoodReactions", "MealComponents", "MealLogs", "Meals", "Measurements", "MedicationDoses", "Medicines", "MedicinesForBabies", "PumpSessionSegments",
        "PumpSessions", "SleepSessions", "SolidFoodClassifications", "SolidFoodHierarchy", "SolidFoodLogs", "SolidFoods",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddTheHome(Schema, Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeTheHomeAway(Schema, Tables);
}
