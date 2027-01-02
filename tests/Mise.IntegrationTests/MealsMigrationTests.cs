using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;

namespace Mise.IntegrationTests;

/// <summary>
/// A home with a pizza night on the plan gets meals with parts (ADR-0017): its pizzas, its two days of leftovers, the dough already made, its saved meals and what it's
/// half way through cooking all read as they did. Taken back to the tables of before, and brought forward again as a deploy does.
/// </summary>
[Collection(MiseCollection.Third)]
public class MealsMigrationTests(MiseFixture fixture)
{
    private const string Before = "20261231225215_RecipePhotos";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> MadeAsync(HttpClient who, string url, object body)
    {
        var response = await who.PostAsJsonAsync(url, body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{url} {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static string Id(JsonNode node) => node["id"]!.GetValue<string>();

    [Fact]
    public async Task Everything_planned_reads_the_same()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(fixture.Database) { Database = "before_meals" };
        await using (var server = Npgsql.NpgsqlDataSource.Create(fixture.Database))
        await using (var make = server.CreateCommand("CREATE DATABASE before_meals")) await make.ExecuteNonQueryAsync(Ct);
        await using var home = new MiseFactory(connection.ConnectionString, fixture.Issuer) { Rounds = false };
        using var who = home.CreateClient();
        who.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await fixture.TokenForAsync("parent"));

        static object Fixed(string text, int minutes) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes } };
        var dough = Id(await MadeAsync(who, "/mise/v1/recipes", new
        {
            title = "Slow dough", servings = 4, bases = 4, baseMm = 300, ingredients = new[] { new { name = "flour", quantity = 600.0, unit = "g" } },
            method = new[]
            {
                Fixed("Mix the flour.", 30),
                new { text = "Leave it in the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 4320, shortestMinutes = 2880, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } },
                Fixed("Divide into {count} and stretch each to {size}.", 30), Fixed("Top and bake them.", 10),
            },
        }));
        static object Topping(string name, double grams) => new { name, quantity = grams, unit = "g", note = "sliced", originalText = $"{grams} g {name}, sliced" };
        var friday = Mise.Server.Plans.Weeks.Today(TimeProvider.System, home.Services.GetRequiredService<Foyer.IZones>()).AddDays(2);
        string On(int days) => friday.AddDays(days).ToString("yyyy-MM-dd");
        var night = Id(await MadeAsync(who, "/mise/v1/meal-entries", new
        {
            date = On(0), slot = "MEAL_SLOT_DINNER", recipeId = dough, servings = 4, serveTime = "18:30",
            pizza = new { sizeMm = 229, tonight = 2, pizzas = new[] { new { name = "Mushroom", count = 4, toppings = new[] { Topping("mushrooms", 60), Topping("cheese", 90) } }, new { name = "Corn", count = 2, toppings = new[] { Topping("corn", 40) } } } },
        }));
        foreach (var (days, kind) in new[] { (1, "Mushroom"), (3, "Corn") })
            await MadeAsync(who, "/mise/v1/meal-entries", new { date = On(days), slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = night, leftoverPizzas = new[] { new { name = kind, count = 2 } } });
        await MadeAsync(who, $"/mise/v1/meal-entries/{night}/parts/1:done", new { done = true });
        await MadeAsync(who, "/mise/v1/saved-pizzas", new { name = "Corn", writtenMm = 300, toppings = new[] { Topping("corn", 70) } });
        await MadeAsync(who, "/mise/v1/saved-meals", new { name = "Soup night", dishes = new object[] { new { title = "Soup", course = "COURSE_MAIN" }, new { title = "Toast", course = "COURSE_SIDE" } } });
        await MadeAsync(who, "/mise/v1/cook-sessions", new { mealEntryId = night });

        string[] pages = [$"/mise/v1/weeks/{On(0)}", $"/mise/v1/weeks/{On(7)}", $"/mise/v1/weeks/{On(0)}/shopping-list", $"/mise/v1/weeks/{On(7)}/shopping-list", "/mise/v1/saved-pizzas", "/mise/v1/saved-meals", "/mise/v1/cook-sessions", $"/mise/v1/recipes/{dough}"];
        async Task<string[]> AllAsync()
        {
            var all = new List<string>();
            foreach (var page in pages) all.Add(await who.GetStringAsync(page, Ct));
            return [.. all];
        }

        var before = await AllAsync();
        Assert.Contains("Mushroom", before[0] + before[1]);
        // As Foyer does when it starts: the owner's work, outside the pool.
        await ModuleDatabase.AsOwnerAsync<MiseDbContext>(home.Services, "mise", async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync(Before, Ct);
            Assert.Contains(await db.Database.GetPendingMigrationsAsync(Ct), m => m.EndsWith("_Meals", StringComparison.Ordinal));
        }, Ct);
        await ModuleDatabase.MigrateItsOwnAsync<MiseDbContext>(home.Services, "mise", Ct);

        Assert.Equal(before, await AllAsync());
    }
}
