using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;

namespace Mise.IntegrationTests;

/// <summary>The API heeds Mise's settings. They're said in a server's files here, so the household the other tests share isn't changed.</summary>
[Collection(MiseCollection.Third)]
public sealed class SettingsApiTests(MiseFixture fixture) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    // Each is a server with connections of its own, and the database has only so many.
    private readonly List<WebApplicationFactory<Program>> servers = [];

    private WebApplicationFactory<Program> With(params (string Key, string Value)[] files)
    {
        servers.Add(fixture.Factory.WithWebHostBuilder(b => { foreach (var (key, value) in files) b.UseSetting(key, value); }));
        return servers[^1];
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in servers) await server.DisposeAsync();
    }

    private async Task<HttpClient> ParentAsync(params (string Key, string Value)[] files)
    {
        var client = With(files).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.TokenForAsync("parent"));
        return client;
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<string> MadeAsync(HttpClient parent, string what, object body) => (string)(await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/{what}", body, Ct)))["id"]!;

    [Fact]
    [Setting("mise.recipes_page")]
    [Setting("mise.recipes_page_most")]
    public async Task An_answer_has_as_many_recipes_as_was_chosen()
    {
        var parent = await ParentAsync(("Mise:RecipesPage", "10"), ("Mise:RecipesPageMost", "11"));
        for (var i = 0; i < 12; i++) await MadeAsync(parent, "recipes", new { title = $"Pie {tag} {i}", servings = 4 });
        async Task<int> CountAsync(string more) => (await ReadAsync(await parent.GetAsync($"/mise/v1/recipes?query={tag}{more}", Ct)))["recipes"]!.AsArray().Count;
        Assert.Equal((10, 11, 3), (await CountAsync(""), await CountAsync("&pageSize=50"), await CountAsync("&pageSize=3")));
    }

    [Fact]
    [Setting("mise.leftovers_latest")]
    public async Task Leftovers_are_refused_later_than_the_home_chose()
    {
        var parent = await ParentAsync(("Mise:LeftoversLatest", "2"));
        var recipe = await MadeAsync(parent, "recipes", new { title = $"Roast {tag}", servings = 4 });
        var roast = await MadeAsync(parent, "meal-entries", new { date = "2061-01-03", slot = "MEAL_SLOT_DINNER", recipeId = recipe });
        Task<HttpResponseMessage> LeftoversAsync(HttpClient who, string date) => who.PostAsJsonAsync("/mise/v1/meal-entries", new { date, slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = roast }, Ct);
        await ReadAsync(await LeftoversAsync(parent, "2061-01-05"));
        var late = await LeftoversAsync(parent, "2061-01-06");
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Contains("more than 2 days", await late.Content.ReadAsStringAsync(Ct));
        // A home that hasn't chosen still has them.
        await ReadAsync(await LeftoversAsync(await fixture.ApiClientAsync("parent"), "2061-01-06"));
    }

    [Fact]
    [Setting("mise.freezer_stale")]
    public async Task A_frozen_meal_is_marked_old_when_the_home_says()
    {
        var parent = await ParentAsync(("Mise:FreezerStale", "1"));
        var soup = await MadeAsync(parent, "freezer-batches", new { name = $"Soup {tag}", portions = 2, frozenOn = DateTime.UtcNow.AddDays(-45).ToString("yyyy-MM-dd") });
        async Task<bool> StaleAsync(HttpClient who) =>
            (bool?)(await ReadAsync(await who.GetAsync("/mise/v1/freezer-batches", Ct)))["batches"]!.AsArray().Single(b => (string)b!["id"]! == soup)!["stale"] ?? false;
        Assert.Equal((true, false), (await StaleAsync(parent), await StaleAsync(await fixture.ApiClientAsync("parent"))));
    }

    [Fact]
    [Setting("mise.cooks_listed")]
    public async Task An_unfinished_cook_is_listed_as_long_as_was_chosen()
    {
        var parent = await ParentAsync(("Mise:CooksListed", "2"));
        var recipe = await MadeAsync(parent, "recipes", new { title = $"Stew {tag}", servings = 4, steps = new[] { "Stir." } });
        var cook = await MadeAsync(parent, "cook-sessions", new { recipeId = recipe });
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var started = DateTimeOffset.UtcNow.AddHours(-3);
            await scope.ServiceProvider.GetRequiredService<MiseDbContext>().CookSessions.Where(s => s.Id == Guid.Parse(cook)).ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedAt, started), Ct);
        }

        async Task<bool> ListedAsync(HttpClient who) => (await who.GetStringAsync("/mise/v1/cook-sessions", Ct)).Contains(cook, StringComparison.Ordinal);
        Assert.Equal((false, true), (await ListedAsync(parent), await ListedAsync(await fixture.ApiClientAsync("parent"))));
    }

    [Fact]
    [Setting("mise.products_first")]
    public async Task The_products_page_starts_with_as_many_as_was_chosen()
    {
        await MadeAsync(await fixture.ApiClientAsync("parent"), "recipes", new { title = $"Salad {tag}", servings = 4, ingredients = Enumerable.Range(0, 6).Select(i => new { name = $"leaf {tag}{i}" }) });
        var pages = await fixture.PageClientAsync("settings-parent", With(("Mise:ProductsFirst", "4")));
        async Task<int> RowsAsync(string more) => (await pages.GetStringAsync("/mise/products?view=needs" + more, Ct)).Split("data-unlinked=").Length - 1;
        Assert.Equal(4, await RowsAsync(""));
        Assert.True(await RowsAsync("&all=true") >= 6);
    }

    [Fact]
    [Setting("mise.oven_heats")]
    [Setting("mise.doneness")]
    public async Task A_roast_is_planned_with_the_homes_oven_and_as_its_liked_there()
    {
        var parent = await ParentAsync(("Mise:OvenHeats", "35"), ("Mise:Doneness", "well_done"));
        var usual = await fixture.ApiClientAsync("parent");
        var guide = (await ReadAsync(await usual.GetAsync("/mise/v1/roast-profiles", Ct)))["profiles"]!.AsArray()
            .First(p => p!["timings"]!.AsArray().Select(t => (string)t!["doneness"]!).ToList() is var d && d.Contains("DONENESS_WELL_DONE") && d.Contains("DONENESS_MEDIUM"))!;
        var recipe = await MadeAsync(usual, "recipes", new { title = $"Roast {tag}", servings = 4, roastProfileId = (string)guide["id"]!, steps = new[] { "Roast it." } });
        var meal = await MadeAsync(usual, "meal-entries", new { date = "2061-02-03", slot = "MEAL_SLOT_DINNER", recipeId = recipe });
        // Weighed, and nobody said how well done.
        await ReadAsync(await usual.PostAsJsonAsync($"/mise/v1/meal-entries/{meal}:roast", new { weightGrams = 2000 }, Ct));

        async Task<(string, int, int)> PlannedAsync(HttpClient who)
        {
            var roast = (await ReadAsync(await who.GetAsync($"/mise/v1/recipes/{recipe}/cook-plan?mealEntryId={meal}&serveTime=2061-02-03T08:30:00Z", Ct)))["roast"]!;
            return ((string)roast["doneness"]!, (int)roast["steps"]!.AsArray().Single(s => (string)s!["kind"]! == "ROAST_STEP_KIND_PREHEAT")!["minutes"]!, (int)roast["targetCoreC"]!);
        }

        int Probe(string doneness) => (int)guide["timings"]!.AsArray().Single(t => (string)t!["doneness"]! == doneness)!["targetCoreC"]!;
        Assert.Equal(("DONENESS_WELL_DONE", 35, Probe("DONENESS_WELL_DONE")), await PlannedAsync(parent));
        Assert.Equal(("DONENESS_MEDIUM", 20, Probe("DONENESS_MEDIUM")), await PlannedAsync(usual));
    }

    /// <summary>Its plan is worked out again each time it's read: started "now", another heating time would have the meat out at another.</summary>
    [Fact]
    [Setting("mise.oven_heats")]
    [Setting("mise.air_fryer_heats")]
    public async Task A_cook_under_way_keeps_the_oven_it_started_with()
    {
        var usual = await fixture.ApiClientAsync("parent");
        var guide = (string)(await ReadAsync(await usual.GetAsync("/mise/v1/roast-profiles", Ct)))["profiles"]![0]!["id"]!;
        var recipe = await MadeAsync(usual, "recipes", new { title = $"Chicken {tag}", servings = 4, roastProfileId = guide, steps = new[] { "Roast it." } });
        var cook = await MadeAsync(usual, "cook-sessions", new { recipeId = recipe, weightGrams = 2000 });

        var changed = await ParentAsync(("Mise:OvenHeats", "5"), ("Mise:AirFryerHeats", "15"));
        async Task<string> PlanAsync(HttpClient who, string id) => (await ReadAsync(await who.GetAsync($"/mise/v1/cook-sessions/{id}", Ct)))["plan"]!["roast"]!.ToJsonString();
        Assert.Equal(await PlanAsync(usual, cook), await PlanAsync(changed, cook));
        // One started there has that home's, wherever it's read.
        var quick = await MadeAsync(changed, "cook-sessions", new { recipeId = recipe, weightGrams = 2000 });
        Assert.NotEqual(await PlanAsync(usual, cook), await PlanAsync(usual, quick));

        // And one from before it was kept is as it was then.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MiseDbContext>().CookSessions.Where(s => s.Id == Guid.Parse(cook))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OvenHeats, (int?)null).SetProperty(x => x.AirFryerHeats, (int?)null), Ct);
        Assert.Equal(await PlanAsync(usual, cook), await PlanAsync(changed, cook));
        foreach (var id in new[] { cook, quick }) await ReadAsync(await usual.PostAsJsonAsync($"/mise/v1/cook-sessions/{id}:finish", new { }, Ct));
    }

    /// <summary>The start sheet, the Cook tab and the reminder all work from what the plan says of it.</summary>
    [Fact]
    [Setting("mise.doneness")]
    public async Task A_planned_roast_goes_by_its_one_cooks_liking_else_the_homes()
    {
        var home = await ParentAsync(("Mise:Doneness", "medium"));
        var (cook, other) = (await PersonIdAsync(home), await MadeAsync(home, "people", new { name = $"Mo {tag}", role = "HOUSEHOLD_ROLE_CHILD", portion = 1 }));
        var guide = (await ReadAsync(await home.GetAsync("/mise/v1/roast-profiles", Ct)))["profiles"]!.AsArray()
            .First(p => p!["timings"]!.AsArray().Select(t => (string)t!["doneness"]!).ToList() is var d && d.Contains("DONENESS_RARE") && d.Contains("DONENESS_MEDIUM"))!;
        var recipe = await MadeAsync(home, "recipes", new { title = $"Beef {tag}", servings = 4, roastProfileId = (string)guide["id"]!, steps = new[] { "Roast it." } });
        var meal = await MadeAsync(home, "meal-entries", new { date = "2061-02-10", slot = "MEAL_SLOT_DINNER", recipeId = recipe });
        async Task<(string, string)> LikedAsync(params string[] cooks)
        {
            var entry = await ReadAsync(await home.PostAsJsonAsync($"/mise/v1/meal-entries/{meal}:cooks", new { personIds = cooks }, Ct));
            var plan = await ReadAsync(await home.GetAsync($"/mise/v1/recipes/{recipe}/cook-plan?mealEntryId={meal}&weightGrams=2000&serveTime=2061-02-10T08:30:00Z", Ct));
            return ((string)entry["likedDoneness"]!, (string)plan["roast"]!["doneness"]!);
        }

        const string Setting = "/v1/people/me/settings/mise.doneness";
        await ReadAsync(await home.PutAsJsonAsync(Setting, new { value = "rare" }, Ct));
        try
        {
            Assert.Equal(("DONENESS_MEDIUM", "DONENESS_MEDIUM"), await LikedAsync());
            Assert.Equal(("DONENESS_RARE", "DONENESS_RARE"), await LikedAsync(cook));
            Assert.Equal(("DONENESS_MEDIUM", "DONENESS_MEDIUM"), await LikedAsync(other));
            Assert.Equal(("DONENESS_MEDIUM", "DONENESS_MEDIUM"), await LikedAsync(cook, other));
        }
        finally
        {
            // As the home has it again.
            await ReadAsync(await home.PutAsJsonAsync(Setting, new { }, Ct));
        }
    }

    private static async Task<string> PersonIdAsync(HttpClient who) =>
        (string)(await ReadAsync(await who.GetAsync("/mise/v1/people", Ct)))["people"]!.AsArray().Single(p => (bool?)p!["isMe"] == true)!["id"]!;

    [Fact]
    [Setting("mise.recipes_page_most")]
    public async Task The_recipes_page_has_them_all_however_few_come_in_one_answer()
    {
        var parent = await ParentAsync(("Mise:RecipesPageMost", "10"));
        for (var i = 0; i < 12; i++) await MadeAsync(parent, "recipes", new { title = $"Tart {tag} {i}", servings = 4 });
        var pages = await fixture.PageClientAsync("settings-parent", With(("Mise:RecipesPageMost", "10")));
        Assert.Equal(12, (await pages.GetStringAsync($"/mise/recipes?q={tag}", Ct)).Split($"Tart {tag} ").Length - 1);
    }

    [Fact]
    [Setting("mise.kept_offline")]
    public async Task A_phone_keeps_as_many_weeks_as_was_chosen_and_again_when_something_it_works_from_changes()
    {
        async Task<JsonNode> DataAsync(params (string, string)[] files) =>
            JsonNode.Parse(await (await fixture.PageClientAsync("settings-parent", With(files))).GetStringAsync("/mise/offline/data", Ct))!;
        static int Days(JsonNode data) => data["saves"]!.AsArray().Count(s => ((string)s!["url"]!).Contains("/day/", StringComparison.Ordinal));
        static string Stamp(JsonNode data) => (string)data["saves"]!.AsArray().Single(s => (string)s!["url"]! == "/mise/more")!["stamp"]!;

        var (usual, one, four) = (await DataAsync(), await DataAsync(("Mise:KeptOffline", "1")), await DataAsync(("Mise:KeptOffline", "4")));
        // Each week's list and plan, this one's too: which day it starts on is the home's to choose.
        // Two pages a week, and Shop today.
        Assert.Equal((3, 5, 9), (one["always"]!.AsArray().Count, usual["always"]!.AsArray().Count, four["always"]!.AsArray().Count));
        Assert.Equal((7, 21), (Days(usual) - Days(one), Days(four) - Days(one)));
        Assert.Equal((20, "18:30"), ((int)usual["ways"]!["ovenHeats"]!, (string)usual["ways"]!["eatAt"]!));

        var slow = await DataAsync(("Mise:OvenHeats", "35"));
        Assert.Equal(35, (int)slow["ways"]!["ovenHeats"]!);
        Assert.Equal(Stamp(usual), Stamp(await DataAsync()));
        Assert.NotEqual(Stamp(usual), Stamp(slow));
    }
}
