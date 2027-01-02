using System.Runtime.CompilerServices;
using Foyer.MadeUp;
using Foyer.Tests;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>A home with something in every table: the invented household that the pictures are of, put in through the API, and by hand what that leaves empty. Made once in a run, and each test has a copy.</summary>
public static class MadeUpHome
{
    private static readonly ConditionalWeakTable<Services, Lazy<Task<Made>>> Kept = [];

    private sealed record Made(string Database, string Keys);

    /// <summary>A model to ask, both stores, and Alex and Sam the first in: as much on as there is.</summary>
    public static readonly string[] Settings =
    [
        .. Arrangement.WithLumen, .. Arrangement.WithGoogle, "--Home:FirstIn=Alex,Sam", "--Home:RateRequests=1000000", "--Coles:Enabled=true",
    ];

    public static readonly string[] Parts = ["mise", "prospera", "potager", "tablinum", "feeding"];

    public static IModule[] Real() => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()];

    /// <summary>What can't be just anything of its type, as the program reads it again or a check looks at two together.</summary>
    internal static readonly Dictionary<string, string> Said = new()
    {
        ["part"] = "'mise'", ["tool"] = "'add_pantry_item'", ["starts"] = "0", ["was"] = "1", ["ends_at"] = "now() + interval '20 minutes'", ["until"] = "now() + interval '1 day'", ["runs_out_at"] = "now() + interval '1 day'",
        ["duration_seconds"] = "1200", ["written_mm"] = "0", ["name_key"] = "'made-up'", ["ingredient_key"] = "'made-up'", ["time_zone"] = "'Australia/Brisbane'", ["zone"] = "'Australia/Brisbane'", ["assistant"] = "'helper'", ["stockcode"] = "'1234567'",
        ["home.calendars.address"] = "NULL", ["home.calendars.source_id"] = "'made-up'", ["home.connections.service"] = "'microsoft-365'", ["home.push_devices.endpoint"] = "'https://push.example/made-up'", ["home.push_devices.enabled"] = "true", ["home.push_devices.is_adult"] = "true",
        ["home.notices.kind"] = "'mise.plans'", ["home.notification_choices.kind"] = "'mise.plans'", ["home.lumen_drafts.arguments"] = "'{}'", ["home.lumen_drafts.lookups"] = "NULL", ["home.assistant_asks.arguments"] = "'{}'", ["home.lumen_messages.seen"] = "NULL", ["home.lumen_messages.about"] = "NULL",
        ["home.homes.latitude_tenths"] = "-300", ["home.homes.longitude_tenths"] = "1500", ["home.merge_requests.other_id"] = "(SELECT id FROM home.people WHERE name = 'Robin' LIMIT 1)", ["home.sent_changes.sent_by"] = "'Alex'",
        ["mise.meal_lines.session_id"] = "NULL", ["mise.pizzas.session_id"] = "NULL", ["mise.pizzas.saved_meal_id"] = "NULL", ["mise.shop_products.size"] = "1", ["mise.shop_products.price_cents"] = "450", ["mise.product_links.url"] = "'https://www.coles.com.au/product/made-up-1234567'",
        ["mise.product_links.pack_unit"] = "'g'", ["mise.cook_sessions.start_time"] = "now()", ["mise.cook_sessions.version"] = "1", ["mise.cook_sessions.meal_entry_id"] = "NULL", ["mise.cook_sessions.frozen_batch_id"] = "NULL", ["mise.cook_sessions.pizza_mm"] = "NULL", ["unit"] = "'g'", ["second_unit"] = "''", ["mise.cook_sessions.each"] = "''",
        ["potager.chores.bed_id"] = "NULL", ["potager.chores.ground_id"] = "NULL", ["potager.chores.area_id"] = "NULL", ["potager.chores.months"] = "0", ["potager.chores.every_count"] = "2", ["potager.chores.every_unit"] = "2", ["potager.chore_records.bed_id"] = "NULL", ["potager.chore_records.ground_id"] = "NULL",
        ["potager.chore_records.area_id"] = "NULL", ["left_with"] = "NULL", ["prospera.share_reports.state"] = "'Draft'", ["prospera.share_reports.content"] = "'\\x01'", ["prospera.feed_accounts.state"] = "'New'", ["prospera.feed_connections.provider"] = "'redbark'", ["prospera.movement_words.meaning"] = "'Buy'",
        ["prospera.assistant_calls.tool"] = "'list_accounts'", ["prospera.assistant_agreements.ends_at"] = "now() + interval '30 days'", ["tablinum.bookings.from"] = "'17:30'", ["tablinum.bookings.until"] = "'18:30'", ["tablinum.bins.lid"] = "'#c0392b'", ["tablinum.bins.body"] = "'#2c3e50'", ["tablinum.bins.every_weeks"] = "1", ["tablinum.bins.on_day"] = "1",
        ["feeding.MealLogs.MealType"] = "'Lunch'", ["feeding.ChatMessages.Role"] = "'User'", ["feeding.ChatMessages.ToolCallsJson"] = "NULL", ["feeding.ChatMessages.ToolResultJson"] = "NULL", ["feeding.ChatMessages.WorkingJson"] = "NULL", ["feeding.ChatMessages.DraftOutcome"] = "NULL",
        ["feeding.ChatConversations.SourceKind"] = "'Manual'", ["feeding.PumpSessionSegments.Breast"] = "'Left'", ["feeding.PumpSessions.Status"] = "'Completed'", ["feeding.AppSettings.Value"] = "'{}'", ["feeding.MedicinesForBabies.Given"] = "true",
    };

    /// <summary>A database of the caller's own with the home in it, and the settings a Foyer on it needs.</summary>
    public static async Task<(string Database, string[] Settings)> CopyAsync(Services services)
    {
        var (database, keys) = await Kept.GetValue(services, s => new(() => MakeAsync(s))).Value;
        return (await services.CopyAsync(database), [.. Settings, $"--DataProtection:KeysPath={keys}"]);
    }

    private static async Task<Made> MakeAsync(Services services)
    {
        var (database, keys) = await ThroughTheApiAsync(services);
        await using var data = NpgsqlDataSource.Create(database);
        var home = Guid.Parse((await Catalogue.AskAsync(data, "SELECT id FROM home.households"))[0][0]);
        var left = await (await Rows.OfAsync(data)).FillAsync(home, Said, CancellationToken.None);
        // Alex's assistant may do all that one may.
        foreach (var part in (string[])[.. Parts, .. Foyer.Host.Assistants.AssistantProof.Own.Select(o => o.Id)])
        {
            await using var let = data.CreateCommand($"DELETE FROM home.assistant_grants WHERE part = '{part}'; INSERT INTO home.assistant_grants (household_id, person_id, assistant, part, may_change, given_at) SELECT household_id, id, 'helper', '{part}', true, now() FROM home.people WHERE name = 'Alex'");
            await let.ExecuteNonQueryAsync();
        }

        return left.Count == 0 ? new(database, keys) : throw new InvalidOperationException("These tables have nothing in them, so nothing there would be found. Say in MadeUpHome.Said what they need:\n" + string.Join('\n', left));
    }

    private static async Task<Made> ThroughTheApiAsync(Services services)
    {
        var keys = Directory.CreateTempSubdirectory("foyer-made-up-").FullName;
        var database = await services.NewDatabaseAsync();
        await using (var foyer = await Arrangement.StartOnAsync(database, services, split: false, Parts, Real, null, [.. Settings, $"--DataProtection:KeysPath={keys}"]))
        {
            var home = new Household(foyer.Address, new Uri(services.Issuer));
            await home.PutAsync("Alex", "v1/weather/place", new { latitude = -30.05, longitude = 150.04, town = "Mallee Hollow", elevationM = 412, climate = "CLIMATE_SUBTROPICAL" });
            await MadeUpProgram.FillAsync(home, new When(TimeProvider.System), TextWriter.Null);
        }

        return new(database, keys);
    }
}
