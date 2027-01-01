using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Mise with Lumen on and a model on your own computer, which is a stand-in: no model is ever asked.</summary>
public sealed class NextTimeFixture : E2eFixture
{
    public const string SentTo = "A model on your own computer";
    public MockGateway Gateway { get; } = new();

    protected override void ConfigureHost(IWebHostBuilder builder) => builder.UseSetting("Lumen:LiteLlm:BaseUrl", "http://gateway.example:4000").UseSetting("Lumen:LiteLlm:ApiKey", MockGateway.Key)
        .UseSetting("Lumen:LiteLlm:DefaultModel", "mock").UseSetting("Lumen:SentTo", SentTo);

    protected override void ConfigureTestServices(IServiceCollection services) => services.AddHttpClient("lumen-gateway").ConfigurePrimaryHttpMessageHandler(() => Gateway).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
}

/// <summary>"Anything to change next time?" after a cook and on its recipe, and the changes that come of it (ADR-0020). NEXT_TIME_SHOTS is a folder for pictures.</summary>
[Collection(E2eCollection.Name)]
public sealed class NextTimeJourneyTests(NextTimeFixture fixture) : IClassFixture<NextTimeFixture>, IAsyncLifetime
{
    private static readonly string? Shots = Environment.GetEnvironmentVariable("NEXT_TIME_SHOTS");
    private static int number;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Gateway.Does = (_, _) => new(JsonSerializer.Serialize(new
        {
            changes = new object[]
            {
                new { what = "Ingredient", number = 4, after = "1/2 tsp salt", minutes = (int?)null, note = 2 },
                new { what = "Step", number = 3, after = "", minutes = (int?)50, note = 2 },
                new { what = "Step", number = 2, after = "Cut the other lemon into wedges, flick out the pips and spread everything on a tray, skin up.", minutes = (int?)null, note = 1 },
            },
        }));
        using var api = await fixture.ApiClientAsync("parent");
        (await api.PostAsJsonAsync("/v1/model-parts/mise:agree", new { sentTo = NextTimeFixture.SentTo, agreed = true, uses = new[] { "mise.improve_recipe" } }, Ct)).EnsureSuccessStatusCode();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private static async Task<string> RecipeAsync(HttpClient api) => (string)(await OkAsync(await api.PostAsJsonAsync("/mise/v1/recipes", new
    {
        title = $"Lemon tray bake {Interlocked.Increment(ref number)}", servings = 4,
        ingredients = new object[] { new { quantity = 1.2, unit = "kg", name = "chicken pieces", originalText = "1.2 kg chicken pieces" }, new { quantity = 2.0, name = "lemons", originalText = "2 lemons" }, new { quantity = 800.0, unit = "g", name = "potatoes", originalText = "800 g potatoes" }, new { quantity = 1.0, unit = "tsp", name = "salt", originalText = "1 tsp salt" } },
        method = new object[]
        {
            new { text = "Juice one lemon over the chicken." }, new { text = "Cut the other lemon into wedges and spread everything on a tray, skin up." },
            new { text = "Roast until the skin is golden and the juices run clear.", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 40 } },
        },
    }, Ct)))["id"]!;

    private static async Task<(string Cook, string Timer)> CookAsync(HttpClient api, string recipe)
    {
        var cook = (string)(await OkAsync(await api.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, servings = 4 }, Ct)))["id"]!;
        return (cook, (string)(await OkAsync(await api.PostAsJsonAsync($"/mise/v1/cook-sessions/{cook}/timers:start", new { stepNumber = 3 }, Ct)))["timers"]![0]!["id"]!);
    }

    /// <summary>A finished cook whose roasting was given ten more minutes.</summary>
    private static async Task<string> CookedAsync(HttpClient api, string recipe)
    {
        var (cook, timer) = await CookAsync(api, recipe);
        await OkAsync(await api.PostAsJsonAsync($"/mise/v1/cook-sessions/{cook}/timers/{timer}:addTime", new { seconds = 600 }, Ct));
        await OkAsync(await api.PostAsJsonAsync($"/mise/v1/cook-sessions/{cook}:finish", new { }, Ct));
        return cook;
    }

    private static async Task NoteAsync(HttpClient api, string recipe, string text) => await OkAsync(await api.PostAsJsonAsync($"/mise/v1/recipes/{recipe}/notes", new { text }, Ct));

    private static async Task FitsAsync(IPage page) => Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"), $"{page.Url} is wider than {page.ViewportSize!.Width}");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_cook_said_is_changed_and_a_note_is_kept_with_the_recipe(bool script)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var recipe = await RecipeAsync(api);
        var cook = await CookedAsync(api, recipe);
        var page = await fixture.SignInAsync("aubrey", script, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/cook?finished={cook}");
        var line = page.Locator("#next-time");
        await Expect(line.Locator(".next-time__offer")).ToContainTextAsync("Step 3 was given 10 more minutes. Make it 50?");
        await FitsAsync(page);
        await line.GetByRole(AriaRole.Button, new() { Name = "Make it 50 min" }).ClickAsync();
        await Expect(line.Locator(".next-time__offer")).ToHaveCountAsync(0);
        Assert.Equal(50, (int)(await OkAsync(await api.GetAsync("/mise/v1/recipes/" + recipe, Ct)))["method"]![2]!["timing"]!["minutes"]!);

        await Expect(page.Locator("#note-after-text")).ToBeHiddenAsync();
        await line.GetByText("Anything to change next time?").First.ClickAsync();
        await page.FillAsync("#note-after-text", "Too salty");
        await page.ClickAsync("#note-after-keep");
        await Expect(line.Locator(".note-line")).ToContainTextAsync("Too salty");
        await line.GetByRole(AriaRole.Link, new() { Name = "Kept with the recipe" }).ClickAsync();
        await Expect(page.Locator("#next-time .note-line")).ToContainTextAsync("Too salty");
        await Expect(page.Locator("#next-time")).ToContainTextAsync("changed 1 thing today");
        await FitsAsync(page);

        await page.Locator("#next-time").GetByRole(AriaRole.Button, new() { Name = "Clear it" }).ClickAsync();
        await Expect(page.Locator("#next-time .note-line")).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Notes_become_changes_each_ticked_and_all_of_it_goes_back(bool script)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var recipe = await RecipeAsync(api);
        await NoteAsync(api, recipe, "Too salty, and the skin needed longer.");
        await NoteAsync(api, recipe, "The lemon pips got in everything.");
        var page = await fixture.SignInAsync("aubrey", script, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}");
        await Expect(page.Locator("#suggest-form")).ToContainTextAsync("Sends these notes and the recipe to a model on your own computer, without anyone's name.");
        await page.ClickAsync("#suggest");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Change the recipe?");
        var boxes = page.Locator("input[name=change]");
        await Expect(boxes).ToHaveCountAsync(3);
        await FitsAsync(page);
        for (var i = 0; i < 3; i++) await Expect(boxes.Nth(i)).Not.ToBeCheckedAsync();

        // Cleared and asked for again: the recipe and its notes are as they were.
        await page.ClickAsync("#drop-changes");
        await Expect(page.Locator("#next-time .note-line")).ToHaveCountAsync(2);
        await Expect(page.Locator("#see-changes")).ToHaveCountAsync(0);
        await page.ClickAsync("#suggest");
        await Expect(boxes).ToHaveCountAsync(3);

        var go = page.Locator("#change-recipe");
        if (script)
        {
            await Expect(go).ToBeDisabledAsync();
            await Expect(go).ToHaveTextAsync("Tick what to change");
            await page.Locator(".change").Nth(0).ClickAsync();
            await Expect(go).ToHaveTextAsync("Change 1 thing");
            await page.Locator(".change").Nth(1).ClickAsync();
            await Expect(go).ToHaveTextAsync("Change 2 things");
        }
        else
        {
            await Expect(go).ToHaveTextAsync("Change the recipe");
            await go.ClickAsync();
            await Expect(page.Locator("#changes-error")).ToContainTextAsync("Tick what to change.");
            await page.Locator(".change").Nth(0).ClickAsync();
            await page.Locator(".change").Nth(1).ClickAsync();
        }

        await go.ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Changed");
        await Expect(page.Locator(".change")).ToHaveCountAsync(2);
        var made = await OkAsync(await api.GetAsync("/mise/v1/recipes/" + recipe, Ct));
        Assert.Equal((0.5, 50), ((double)made["ingredients"]![3]!["quantity"]!, (int)made["method"]![2]!["timing"]!["minutes"]!));

        await page.ClickAsync("#put-back");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Put back");
        var back = await OkAsync(await api.GetAsync("/mise/v1/recipes/" + recipe, Ct));
        Assert.Equal((1, 40), ((double)back["ingredients"]![3]!["quantity"]!, (int)back["method"]![2]!["timing"]!["minutes"]!));
        await page.GetByRole(AriaRole.Link, new() { Name = "Back to the recipe" }).Last.ClickAsync();
        await Expect(page.Locator("#next-time .note-line")).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task A_child_leaves_a_note_and_is_offered_no_changes()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var recipe = await RecipeAsync(api);
        var cook = await CookedAsync(api, recipe);
        await NoteAsync(api, recipe, "Too salty");
        var page = await fixture.SignInAsync("child-robin", width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/cook?finished={cook}");
        await Expect(page.Locator("#next-time")).ToBeVisibleAsync();
        await Expect(page.Locator(".next-time__offer")).ToHaveCountAsync(0);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}");
        await Expect(page.Locator("#suggest")).ToHaveCountAsync(0);
        await page.Locator("#note-add > summary").ClickAsync();
        await page.FillAsync("#note-add-text", "More potatoes");
        await page.ClickAsync("#note-add-keep");
        await Expect(page.Locator(".note-line")).ToHaveCountAsync(2);
        // Only their own.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Clear it" })).ToHaveCountAsync(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_start_sheet_says_the_latest_note_and_keeps_it_open(bool script)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var recipe = await RecipeAsync(api);
        var page = await fixture.SignInAsync("aubrey", script, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}/prep");
        await Expect(page.Locator("#start-panel")).ToBeVisibleAsync();
        await Expect(page.Locator("#latest-note")).ToHaveCountAsync(0);
        const string Long = "Too salty, and the potatoes wanted another ten minutes by themselves before the chicken went in on top of them.";
        await NoteAsync(api, recipe, "An older one");
        await NoteAsync(api, recipe, Long);
        await page.ReloadAsync();
        var note = page.Locator("#latest-note");
        await Expect(note.Locator("summary")).ToContainTextAsync("Last time: Too salty");
        Assert.InRange((await note.BoundingBoxAsync())!.Height, 40, 60);
        Assert.True((await note.BoundingBoxAsync())!.Y < (await page.Locator("#start-panel input[name=servings]").BoundingBoxAsync())!.Y);
        await note.Locator("summary").ClickAsync();
        await Expect(note.Locator("p").First).ToBeVisibleAsync();
        await Expect(note.Locator("p").First).ToHaveTextAsync(Long);
        if (!script) return;
        var again = page.WaitForResponseAsync(r => r.Url.Contains("_prep-sheet", StringComparison.Ordinal));
        await page.Locator("#start-panel input[name=servings]").FillAsync("6");
        await page.Locator("#start-panel input[name=servings]").BlurAsync();
        await again;
        await Expect(note.Locator("p").First).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(true, 390)]
    [InlineData(false, 390)]
    [InlineData(true, 1280)]
    public async Task A_ringing_timer_is_given_five_more_minutes_and_twice_is_ten(bool script, int width)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (cook, timer) = await CookAsync(api, await RecipeAsync(api));
        await using (var db = Npgsql.NpgsqlDataSource.Create(fixture.Database))
        await using (var command = db.CreateCommand("UPDATE mise.cook_session_timers SET ends_at = now() - interval '5 seconds' WHERE id = $1"))
        {
            command.Parameters.Add(new() { Value = Guid.Parse(timer) });
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var page = await fixture.SignInAsync("aubrey", script, width, 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/cook/sessions/{cook}?step=3");
        var more = page.GetByRole(AriaRole.Button, new() { NameRegex = new("^5 more minutes") }).Filter(new() { Visible = true }).First;
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Stop alarm" }).Filter(new() { Visible = true }).First).ToBeVisibleAsync();
        await FitsAsync(page);
        if (Shots is not null && script) await page.ScreenshotAsync(new() { Path = Path.Combine(Shots, $"8-ringing-{width}.png") });
        await more.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Stop alarm" })).ToHaveCountAsync(0);
        async Task<int> AddedAsync() => (int)(await OkAsync(await api.GetAsync("/mise/v1/cook-sessions/" + cook, Ct)))["timers"]![0]!["addedSeconds"]!;
        Assert.Equal(300, await AddedAsync());
        // On the time it was given it can be given more.
        await more.ClickAsync();
        await Expect(page.Locator(".timer__time").Filter(new() { Visible = true }).First).ToHaveTextAsync(new Regex(@"^(10:00|9:[45]\d)$"));
        Assert.Equal(600, await AddedAsync());
        await FitsAsync(page);
        if (Shots is not null && script) await page.ScreenshotAsync(new() { Path = Path.Combine(Shots, $"9-more-{width}.png") });
    }

    [Fact]
    public async Task With_no_connection_a_note_waits_to_be_sent()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var recipe = await RecipeAsync(api);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, serviceWorker: true);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}");
        await page.Locator("#note-add > summary").ClickAsync();
        await page.Context.SetOfflineAsync(true);
        await page.FillAsync("#note-add-text", "Too salty");
        await page.ClickAsync("#note-add-keep");
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("1 change to send");
        await Expect(page.Locator("#sync-bar li")).ToContainTextAsync(new Regex("^A note on Lemon tray bake \\d+: “Too salty”"));
        await page.Context.SetOfflineAsync(false);
        for (var i = 0; i < 60; i++)
        {
            if ((await OkAsync(await api.GetAsync($"/mise/v1/recipes/{recipe}/notes", Ct)))["notes"] is JsonArray { Count: 1 } notes)
            {
                Assert.Equal("Too salty", (string)notes[0]!["text"]!);
                return;
            }

            await Task.Delay(500, Ct);
        }

        Assert.Fail("The note was never sent.");
    }

    /// <summary>The cook is finished, and the page after says the recipe has no room, with what was written. One cleared, it's kept.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_note_there_is_no_room_for_is_kept_once_there_is(bool script)
    {
        using var api = await fixture.ApiClientAsync("parent");
        (await api.PutAsJsonAsync("/v1/settings/mise.recipe_notes_each", new { value = "5" }, Ct)).EnsureSuccessStatusCode();
        try
        {
            var recipe = await RecipeAsync(api);
            for (var i = 1; i <= 5; i++) await NoteAsync(api, recipe, $"Older note {i}");
            var (cook, _) = await CookAsync(api, recipe);
            var page = await fixture.SignInAsync("aubrey", script, width: 390, height: 844);
            await page.GotoAsync($"{fixture.BaseUrl}/mise/cook/sessions/{cook}/finish");
            await page.FillAsync("#note", "Less lemon next time");
            await page.ClickAsync("#finish");
            await Expect(page.Locator("#cook-finished")).ToContainTextAsync("is finished");
            await Expect(page.Locator("#note-no-room")).ToHaveTextAsync("This recipe has 5 notes already. Clear one to keep this.");
            await Expect(page.Locator("#note-waits")).ToHaveTextAsync("Less lemon next time");
            await FitsAsync(page);
            if (Shots is not null && script) await page.ScreenshotAsync(new() { Path = Path.Combine(Shots, "10-no-room-390.png"), FullPage = true });
            await page.Locator("#next-time .note-line").Last.GetByRole(AriaRole.Button).ClickAsync();
            await Expect(page.Locator("#note-after-text")).ToHaveValueAsync("Less lemon next time");
            if (Shots is not null && script) await page.ScreenshotAsync(new() { Path = Path.Combine(Shots, "11-room-390.png"), FullPage = true });
            await page.ClickAsync("#note-after-keep");
            await Expect(page.Locator("#next-time .note-line")).ToHaveCountAsync(1);
            await Expect(page.Locator("#next-time .note-line")).ToContainTextAsync("Less lemon next time");
            await Expect(page.Locator("#note-waits, #note-room")).ToHaveCountAsync(0);
        }
        finally
        {
            (await api.PostAsJsonAsync("/v1/settings/mise.recipe_notes_each:reset", new { }, Ct)).EnsureSuccessStatusCode();
        }
    }

    [Theory]
    [InlineData(320, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(820, ColorScheme.Light)]
    [InlineData(820, ColorScheme.Dark)]
    [InlineData(1440, ColorScheme.Light)]
    [InlineData(1440, ColorScheme.Dark)]
    public async Task Each_screen_fits(int width, ColorScheme scheme)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var recipe = await RecipeAsync(api);
        var cook = await CookedAsync(api, recipe);
        var page = await fixture.SignInAsync("aubrey", width: width, height: width < 600 ? 844 : 1000, colorScheme: scheme);
        async Task ShootAsync(string name)
        {
            await FitsAsync(page);
            if (Shots is null) return;
            await page.WaitForTimeoutAsync(350);
            await page.ScreenshotAsync(new() { Path = Path.Combine(Shots, $"{name}-{width}-{scheme.ToString().ToLowerInvariant()}.png") });
        }

        await page.GotoAsync($"{fixture.BaseUrl}/mise/cook?finished={cook}");
        await ShootAsync("1-after");
        await page.Locator("#note-after > summary").ClickAsync();
        await ShootAsync("2-after-open");
        await NoteAsync(api, recipe, "Too salty, and the skin needed longer.");
        await NoteAsync(api, recipe, "The lemon pips got in everything.");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}");
        await page.Locator("#next-time").EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await ShootAsync("3-recipe");
        await page.ClickAsync("#suggest");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Change the recipe?");
        await ShootAsync("4-suggested");
        // The bar is at the foot of the screen, over nothing.
        var bar = (await page.Locator(".improve .actionbar").BoundingBoxAsync())!;
        if (width < 600) Assert.InRange(bar.Y + bar.Height, 700, page.ViewportSize!.Height - 50);
        await page.Locator(".change").Nth(0).ClickAsync();
        await page.Locator(".change").Nth(1).ClickAsync();
        await ShootAsync("5-ticked");
        await page.ClickAsync("#change-recipe");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Changed");
        await ShootAsync("6-changed");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}/prep");
        await Expect(page.Locator("#latest-note")).ToBeVisibleAsync();
        await ShootAsync("7-start");
    }
}
