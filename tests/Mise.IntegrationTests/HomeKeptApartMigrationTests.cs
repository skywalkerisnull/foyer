using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Mise.Server.Data;
using Npgsql;

namespace Mise.IntegrationTests;

/// <summary>
/// Giving Mise's tables the home (ADR-0028, step 6) with a home's rows in them: every row is there after, the same, with that home's id; the version before still writes rows that are right; and how long its writes
/// waited meanwhile.
/// </summary>
[Collection(MiseCollection.Third)]
public class HomeKeptApartMigrationTests(MiseFixture fixture, ITestOutputHelper output)
{
    private const string Before = "20270102082610_PlanNews";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> MadeAsync(HttpClient who, string url, object body)
    {
        var response = await who.PostAsJsonAsync(url, body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{url} {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<List<string>> ColumnAsync(NpgsqlDataSource data, string sql)
    {
        var all = new List<string>();
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) all.Add(reader.GetString(0));
        return all;
    }

    /// <summary>Every row of every one of Mise's tables, without the home: what mustn't change.</summary>
    private static async Task<SortedDictionary<string, List<string>>> RowsAsync(NpgsqlDataSource data)
    {
        var all = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in await ColumnAsync(data, "SELECT tablename::text FROM pg_tables WHERE schemaname = 'mise' AND tablename NOT LIKE '\\_%' ORDER BY 1"))
            all[table] = await ColumnAsync(data, $"SELECT (to_jsonb(t) - ARRAY['household_id', 'created_by_person_id', 'sent_by_person_id', 'said_by_person_id', 'shopped_by_person_id', 'by_person_id', 'undone_by_person_id', 'changed_by_person_id'] - CASE WHEN '{table}' = 'people' THEN 'person_id' ELSE '' END)::text FROM mise.\"{table}\" t ORDER BY 1");
        return all;
    }

    [Fact]
    public async Task Every_row_is_the_same_with_the_homes_id_and_writes_barely_wait()
    {
        await using (var server = NpgsqlDataSource.Create(fixture.Database))
        await using (var make = server.CreateCommand("CREATE DATABASE before_home")) await make.ExecuteNonQueryAsync(Ct);
        var connection = new NpgsqlConnectionStringBuilder(fixture.Database) { Database = "before_home" }.ConnectionString;
        await using var home = new MiseFactory(connection, fixture.Issuer);
        using var who = home.CreateClient();
        who.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await fixture.TokenForAsync("parent"));

        foreach (var (starters, add) in new[] { ("starter-recipes", "starter-recipes:add"), ("starter-pizzas", "starter-pizzas:add") })
        {
            var offered = JsonNode.Parse(await who.GetStringAsync($"/mise/v1/{starters}", Ct))!.AsObject().Select(p => p.Value).OfType<JsonArray>().First();
            await MadeAsync(who, $"/mise/v1/{add}", new { starterIds = offered.Take(6).Select(s => s!["starterId"]!.GetValue<string>()).ToArray() });
        }

        var recipe = (await MadeAsync(who, "/mise/v1/recipes", new { title = "Made-up soup", servings = 4, ingredients = new[] { new { name = "leek", quantity = 2.0 } }, steps = new[] { "Chop.", "Simmer." } }))["id"]!.GetValue<string>();
        await MadeAsync(who, "/mise/v1/saved-meals", new { name = "Made-up night", dishes = new object[] { new { title = "Soup", course = "COURSE_MAIN" }, new { title = "Toast", course = "COURSE_SIDE" } } });
        var today = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd");
        var meal = (await MadeAsync(who, "/mise/v1/meal-entries", new { date = today, slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4, serveTime = "18:30" }))["id"]!.GetValue<string>();
        await MadeAsync(who, "/mise/v1/cook-sessions", new { mealEntryId = meal });
        await MadeAsync(who, $"/mise/v1/weeks/{today}/shopping-list:check", new { key = "leek", @checked = true });
        await MadeAsync(who, "/mise/v1/pantry-items", new { name = "Made-up peas", location = "PANTRY_LOCATION_FREEZER", inSeason = true });
        await MadeAsync(who, "/mise/v1/freezer-batches", new { name = "Made-up chilli", portions = 6 });
        await MadeAsync(who, "/mise/v1/takeaway-places", new { name = "Made-up Thai" });
        await MadeAsync(who, "/mise/v1/product-links", new { ingredient = "semolina", url = "https://www.coles.com.au/product/made-up-semolina-500g-7700001" });
        await MadeAsync(who, $"/mise/v1/recipes/{recipe}/notes", new { text = "Less salt.", cookSessionId = "" });

        // As Foyer does when it starts: the owner's work, outside the pool.
        Task BackAsync() => ModuleDatabase.AsOwnerAsync<MiseDbContext>(home.Services, "mise", db => db.GetService<IMigrator>().MigrateAsync(Before, Ct), Ct);

        await using var data = NpgsqlDataSource.Create(connection);
        await BackAsync();
        Assert.Empty(await ColumnAsync(data, "SELECT table_name::text FROM information_schema.columns WHERE table_schema = 'mise' AND column_name = 'household_id'"));
        var before = await RowsAsync(data);
        Assert.All(new[] { "recipes", "recipe_ingredients", "meal_entries", "cook_sessions", "pantry_items", "freezer_batches", "saved_meals", "pizzas", "people" }, t => Assert.NotEmpty(before[t]));

        // Somebody writing all the while, as the version before does. Their rows are taken away again after.
        var (longest, writes) = (TimeSpan.Zero, 0);
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var writing = Task.Run(async () =>
        {
            while (!enough.IsCancellationRequested)
            {
                // One table a time: a transaction over several may meet the migration the other way round, and PostgreSQL ends one of the two.
                foreach (var write in new[] { "UPDATE mise.pantry_items SET name = name", "UPDATE mise.meal_entries SET created_at = created_at", "UPDATE mise.recipes SET updated_at = updated_at" })
                {
                    var clock = Stopwatch.StartNew();
                    await using var command = data.CreateCommand(write);
                    await command.ExecuteNonQueryAsync(Ct);
                    if (clock.Elapsed > longest) longest = clock.Elapsed;
                }

                writes++;
                await Task.Delay(5, Ct);
            }
        }, Ct);
        var took = Stopwatch.StartNew();
        await ModuleDatabase.MigrateItsOwnAsync<MiseDbContext>(home.Services, "mise", Ct);
        took.Stop();
        await enough.CancelAsync();
        await writing;
        output.WriteLine($"Migrating took {took.ElapsedMilliseconds} ms; the longest of {writes} writes meanwhile waited {longest.TotalMilliseconds:0} ms.");
        Assert.True(longest < TimeSpan.FromSeconds(5), $"A write waited {longest}.");

        var after = await RowsAsync(data);
        Assert.Equal(before.Keys, after.Keys);
        Assert.All(before, t => Assert.Equal(t.Value, after[t.Key]));
        var one = Assert.Single(await ColumnAsync(data, "SELECT id::text FROM home.households"));
        foreach (var table in before.Where(t => t.Value.Count > 0).Select(t => t.Key))
            Assert.Equal([one], await ColumnAsync(data, $"SELECT DISTINCT household_id::text FROM mise.\"{table}\""));

        // The version before says nothing of a home, and its rows are the one home's.
        await using (var old = data.CreateCommand("INSERT INTO mise.products_not_same (ingredient, other) VALUES ('made-up flour', 'made-up flower') ON CONFLICT DO NOTHING")) await old.ExecuteNonQueryAsync(Ct);
        Assert.Equal([one], await ColumnAsync(data, "SELECT household_id::text FROM mise.products_not_same WHERE ingredient = 'made-up flour'"));

        // And the app reads what it did.
        Assert.Contains("Made-up soup", await who.GetStringAsync($"/mise/v1/weeks/{today}", Ct), StringComparison.Ordinal);
    }
}
