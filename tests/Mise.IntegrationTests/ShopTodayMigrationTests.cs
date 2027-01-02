using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;

namespace Mise.IntegrationTests;

/// <summary>
/// A home half way through a shop gets ADR-0018: ticks, a week shopped and nine products sent to Coles, and meals planned and changed since. What's still to buy, and what
/// would go to Coles, is what the version before said of the same home.
/// </summary>
[Collection(MiseCollection.Third)]
public class ShopTodayMigrationTests(MiseFixture fixture)
{
    private const string Before = "20270101052201_MealLinesFor";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_list_is_the_same_the_minute_after_as_the_minute_before()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(fixture.Database) { Database = "before_shop_today" };
        await using (var server = Npgsql.NpgsqlDataSource.Create(fixture.Database))
        await using (var make = server.CreateCommand("CREATE DATABASE before_shop_today")) await make.ExecuteNonQueryAsync(Ct);
        await using var home = new MiseFactory(connection.ConnectionString, fixture.Issuer) { Rounds = false };
        await using var coles = home.WithWebHostBuilder(b => b.UseSetting("Coles:Enabled", "true"));
        using var who = coles.CreateClient();
        who.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await fixture.TokenForAsync("parent"));

        async Task<JsonNode> PostAsync(string path, object body)
        {
            var response = await who.PostAsJsonAsync("/mise/v1/" + path, body, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{path} {(int)response.StatusCode}: {text}");
            return JsonNode.Parse(text)!;
        }

        var saturday = new DateOnly(2061, 1, 1);
        string On(int days) => saturday.AddDays(days).ToString("yyyy-MM-dd");
        async Task<string> RecipeAsync(string title, params (string Name, double Quantity, string Unit)[] lines) =>
            (string)(await PostAsync("recipes", new { title, servings = 4, ingredients = lines.Select(l => new { name = l.Name, quantity = l.Quantity, unit = l.Unit }) }))["id"]!;
        async Task<string> PlanAsync(int day, string recipe, int servings = 4) => (string)(await PostAsync("meal-entries", new { date = On(day), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings }))["id"]!;

        string[] products = ["beef mince 500g", "chicken thighs 600g", "yoghurt 1kg", "tortillas 8 pack", "carrots 1kg", "pasta sauce 700g", "coconut milk 400ml", "spinach 280g", "rice 1kg"];
        foreach (var (product, i) in products.Select((p, i) => (p, i)))
            await PostAsync("product-links", new { ingredient = product[..product.IndexOfAny([.. "0123456789"])].Trim(), url = $"https://www.coles.com.au/product/made-up-{product.Replace(' ', '-')}-900000{i}" });
        await PostAsync("pantry-items", new { name = "onions", location = "PANTRY_LOCATION_PANTRY" });
        var chilli = await RecipeAsync("Bean chilli", ("beef mince", 500, "g"), ("onions", 1, ""), ("kidney beans", 2, "can"), ("rice", 300, "g"), ("salt", 1, "tsp"));
        var tacos = await RecipeAsync("Tacos", ("chicken thighs", 600, "g"), ("tortillas", 8, ""), ("coriander", 1, "bunch"));
        var bake = await RecipeAsync("Pasta bake", ("beef mince", 400, "g"), ("pasta sauce", 700, "g"), ("carrots", 300, "g"), ("olive oil", 2, "tbsp"));
        var curry = await RecipeAsync("Coconut curry", ("chicken thighs", 500, "g"), ("coconut milk", 400, "ml"), ("spinach", 280, "g"), ("coriander", 1, "bunch"), ("yoghurt", 200, "g"));
        var salad = await RecipeAsync("Salad", ("cucumber", 1, ""), ("feta", 100, "g"));
        await PlanAsync(-5, salad);
        await PlanAsync(0, chilli);
        await PlanAsync(1, tacos);
        var baked = await PlanAsync(3, bake);
        await PlanAsync(4, curry);
        // Shopped for now. Since then: another curry and more tacos, and more people for the bake.
        var shop = DateTimeOffset.UtcNow;
        await PlanAsync(5, curry);
        await PlanAsync(6, tacos);
        // Next Saturday's, whose dough is made in this week, and next week's list has been sent too: packs of the same mince, for its own meals.
        static object Fixed(string text) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 30 } };
        var flatbread = (string)(await PostAsync("recipes", new
        {
            title = "Mince flatbread", servings = 4, ingredients = new object[] { new { name = "bakers flour", quantity = 500.0, unit = "g" }, new { name = "beef mince", quantity = 700.0, unit = "g" } },
            method = new[] { Fixed("Mix the {bakers flour} with water."), new { text = "Leave it in the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 4320, shortestMinutes = 2880, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } }, Fixed("Top with the {beef mince} and bake.") },
        }))["id"]!;
        await PlanAsync(7, flatbread);
        await PostAsync($"meal-entries/{baked}:eaters", new { servings = 8 });

        await using var data = Npgsql.NpgsqlDataSource.Create(connection.ConnectionString);
        async Task SqlAsync(string sql, params object[] values)
        {
            await using var command = data.CreateCommand(sql);
            foreach (var value in values) command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = value });
            await command.ExecuteNonQueryAsync(Ct);
        }

        // As Foyer does when it starts: the owner's work, outside the pool.
        await ModuleDatabase.AsOwnerAsync<MiseDbContext>(home.Services, "mise", async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync(Before, Ct);
            var mise = db.Model.GetDefaultSchema() ?? "mise";
            foreach (var (key, ticked) in new[] { ("salt", true), ("coriander", true), ("kidney bean", true), ("rice", false), ("olive oil", false) })
                await SqlAsync($"INSERT INTO {mise}.shopping_checks (week_start, item_key, checked, checked_at) VALUES ($1, $2, $3, $4)", saturday, key, ticked, shop);
            foreach (var (packs, i) in new[] { 2, 2, 1, 1, 1, 1, 1, 1, 1 }.Select((p, i) => (p, i)))
                await SqlAsync($"INSERT INTO {mise}.coles_sends (week_start, stockcode, name, quantity, sent_by, sent_at) VALUES ($1, $2, $3, $4, 'made up', $5)", saturday, $"900000{i}", "Made up " + products[i], packs, shop);
            await SqlAsync($"INSERT INTO {mise}.coles_sends (week_start, stockcode, name, quantity, sent_by, sent_at) VALUES ($1, '9000000', 'Made up beef mince 500g', 2, 'made up', $2)", saturday.AddDays(7), shop);
            await SqlAsync($"INSERT INTO {mise}.shopping_checks (week_start, item_key, checked, checked_at) VALUES ($1, 'cucumber', true, $2)", saturday.AddDays(-7), shop);
            await SqlAsync($"INSERT INTO {mise}.shopped_weeks (week_start, via, shopped_by, shopped_at) VALUES ($1, 1, 'made up', $2)", saturday.AddDays(-7), shop);
        }, Ct);
        await ModuleDatabase.MigrateItsOwnAsync<MiseDbContext>(home.Services, "mise", Ct);

        async Task<JsonNode> ListAsync(string path) => JsonNode.Parse(await who.GetStringAsync("/mise/v1/" + path, Ct))!;
        static string[] Keys(JsonNode list, bool ticked) => [.. list["items"]!.AsArray().Where(i => (i!["checked"]?.GetValue<bool>() ?? false) == ticked).Select(i => (string)i!["key"]!)];
        static string[] Packs(JsonNode list, string which) => [.. (list["colesTrolley"]![which]?.AsArray() ?? []).Select(l => $"{((string)l!["name"]!).ToLowerInvariant().Replace("made up ", "")}: {l["quantity"]}").Order(StringComparer.Ordinal)];

        // As the version before worked it out: a tick held for the whole item, and what was sent came off what the week needs.
        var list = await ListAsync($"weeks/{On(0)}/shopping-list");
        Assert.Equal(["bakers flour", "beef mince", "carrot", "chicken thigh", "coconut milk", "olive oil", "pasta sauce", "rice", "spinach", "tortilla", "yoghurt"], Keys(list, false));
        Assert.Equal(["coriander", "kidney bean", "onion", "salt"], Keys(list, true));
        string[] toSend = ["beef mince 500g: 1", "chicken thighs 600g: 2", "coconut milk 400ml: 1", "pasta sauce 700g: 1", "spinach 280g: 1", "tortillas 8 pack: 1"];
        Assert.Equal(toSend, Packs(list, "lines"));
        Assert.Equal(9, Packs(list, "sent").Length);
        Assert.Contains("beef mince 500g: 2", Packs(list, "sent")); // next week's two aren't this week's
        var last = await ListAsync($"weeks/{On(-7)}/shopping-list");
        // Marked done with something unticked: nobody was asked whether they'd got it, so it's still listed, on either list.
        Assert.Equal(["feta"], Keys(last, false));
        Assert.Equal(["feta"], Keys(await ListAsync($"shopping-days?days.fromDate={On(-7)}&days.untilDate={On(-1)}"), false));
        Assert.NotNull(last["shoppedTime"]);

        // Shop today has the same over those days, and sends the same, once.
        object days = new { fromDate = On(0), untilDate = On(6) };
        var some = await ListAsync($"shopping-days?days.fromDate={On(0)}&days.untilDate={On(6)}");
        Assert.Equal(Keys(list, false), Keys(some, false));
        Assert.Equal(toSend, Packs(some, "lines"));
        await PostAsync("shopping-days:sendToColes", new { days });
        Assert.Empty(Packs(await ListAsync($"weeks/{On(0)}/shopping-list"), "lines"));

        // One ticked now and the rest still listed: what went for it doesn't go again.
        await PostAsync($"weeks/{On(0)}/shopping-list:check", new { key = "chicken thigh", @checked = true });
        Assert.Empty(Packs(await ListAsync($"weeks/{On(0)}/shopping-list"), "lines"));
    }
}
