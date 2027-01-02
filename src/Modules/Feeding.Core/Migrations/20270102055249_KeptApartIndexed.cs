using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>What's one of a kind in a home, and the indexes that find its rows, with the home first.</summary>
public partial class _20270102055249_KeptApartIndexed : Migration
{
    /// <summary>
    /// What's made once by a number of its own. IndexTheHome takes a uuid for somebody's, which no two homes have the same. This one isn't Foyer's to give: a page or an app sends it, and it's in the file of
    /// everything, which a family may bring to another home. So its index has the home too, and step 14 drops the old one by hand.
    /// </summary>
    internal static readonly string[] MadeOnce =
        ["Babies", "ChatMessages", "Events", "FeedingEntries", "FoodPlans", "FoodReactions", "MealLogs", "Meals", "Measurements", "MedicationDoses", "SleepSessions", "SolidFoodLogs", "SolidFoods"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // They can be read meanwhile.
        _20270102055236_KeptApart.TakeAllAtOnce(migrationBuilder, "SHARE");
        migrationBuilder.IndexTheHome(_20270102055236_KeptApart.Schema, _20270102055236_KeptApart.Tables);
        foreach (var table in MadeOnce) migrationBuilder.CreateIndex($"IX_{table}_ClientId_home", table, ["household_id", "ClientId"], _20270102055236_KeptApart.Schema, unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        _20270102055236_KeptApart.TakeAllAtOnce(migrationBuilder, "ACCESS EXCLUSIVE");
        migrationBuilder.TakeIndexesAway(_20270102055236_KeptApart.Schema, _20270102055236_KeptApart.Tables);
    }
}
