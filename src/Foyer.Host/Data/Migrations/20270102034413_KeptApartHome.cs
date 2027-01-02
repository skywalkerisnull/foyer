using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <summary>
/// Step 6 of keeping homes apart (ADR-0028), for Foyer's own tables: the home in each, and foreign keys with it beside the old. The old go in step 14.
/// <c>sign_ins</c> has it too, which is read before a home is known: the model doesn't say so, and a row has it from the column's default.
/// </summary>
public partial class _20270102034413_KeptApartHome : Migration
{
    internal static readonly string[] Tables =
    [
        "access_changes", "assistant_acts", "assistant_asks", "assistant_grants", "calendar_events", "calendars", "cleared_attention", "climate_months", "connections", "feature_choices",
        "files", "heard_back", "home_months", "homes", "lumen_conversations", "lumen_drafts", "lumen_messages", "lumen_use", "memberships", "merge_requests", "merges", "model_use", "moves",
        "moving_jobs", "notices", "notification_choices", "notifications_sent", "people", "person_access", "push_devices", "sent_changes", "setup_own_steps", "setup_steps", "sign_ins", "weather_days",
        "weather_hours", "weather_place",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A database that's just been made has no home yet, and every table there is to come takes its id. Foyer finds this one as it starts (HouseholdRecords).
        migrationBuilder.Sql("INSERT INTO home.households (id, name, created_at) SELECT gen_random_uuid(), 'Home', now() WHERE NOT EXISTS (SELECT 1 FROM home.households)");
        migrationBuilder.AddTheHome(HomeDbContext.Schema, Tables);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        // Memberships had it before.
        migrationBuilder.TakeTheHomeAway(HomeDbContext.Schema, [.. Tables.Where(t => t != "memberships")]);
}
