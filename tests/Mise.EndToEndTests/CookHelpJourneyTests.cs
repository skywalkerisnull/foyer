using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Mise with Lumen on, and a stand-in for the gateway: no model is ever asked.</summary>
public sealed class CookHelpFixture : E2eFixture
{
    public MockGateway Gateway { get; } = new() { Aliases = ["mock", "blind"], Looks = new() { ["mock"] = true, ["blind"] = false } };

    protected override void ConfigureHost(IWebHostBuilder builder) => builder.UseSetting("Lumen:LiteLlm:BaseUrl", "http://gateway.example:4000").UseSetting("Lumen:LiteLlm:ApiKey", MockGateway.Key)
        .UseSetting("Lumen:LiteLlm:DefaultModel", "mock").UseSetting("Lumen:SentTo", "DeepSeek, in China")
        .UseSetting("Lumen:Models:0:Alias", "blind").UseSetting("Lumen:Models:0:Title", "Words alone").UseSetting("Lumen:Models:0:SentTo", "DeepSeek, in China");

    protected override void ConfigureTestServices(IServiceCollection services) => services.AddHttpClient("lumen-gateway").ConfigurePrimaryHttpMessageHandler(() => Gateway).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
}

/// <summary>"Does this look right?" in cook mode (ADR-0012): the button in the bar, the sheet over the step, a photo looked at before it goes, the answer and what it suggests.</summary>
[Collection(E2eCollection.Name)]
public sealed class CookHelpJourneyTests(CookHelpFixture fixture) : IClassFixture<CookHelpFixture>, IAsyncLifetime
{
    private static readonly string? Shots = Environment.GetEnvironmentVariable("COOK_HELP_SHOTS");
    private static int number;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Gateway.Asked.Clear();
        fixture.Gateway.Does = (_, _) => new(Said());
        using var api = await fixture.ApiClientAsync("parent");
        await AgreeAsync(api, true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task AgreeAsync(HttpClient api, bool agreed) =>
        (await api.PostAsJsonAsync("/v1/model-parts/mise:agree", new { sentTo = "DeepSeek, in China", agreed, uses = new[] { "mise.cook_help" } }, Ct)).EnsureSuccessStatusCode();

    private static string Said(string verdict = "Too wet, easy to fix", string why = "It should pull away from the bowl by now. Yours is still pooling at the edge.") => JsonSerializer.Serialize(new
    {
        verdict, why, steps = new[] { "Sprinkle over 2 tablespoons of flour and fold it in.", "Cover it and rest for 5 more minutes.", "Poke it. It should spring back slowly." }, howSure = "FairlySure",
        cantTell = "A photo can't show how it feels.", asksIfFoodIsSafe = false, timer = new { label = "Mix in the flour", minutes = 3 }, recipeNote = "needed 1/2 cup more flour", askNext = new[] { "It's still sticky", "How wet is too wet?" },
    });

    private static FilePayload Photo => new() { Name = "IMG_0001.jpg", MimeType = "image/jpeg", Buffer = TestPhotos.WithPlace(TestPhotos.Dough(2400, 1800)) };

    /// <summary>A cook on its second step, a rest; or a roast chicken's.</summary>
    private async Task<(string Step, string Id, string Recipe)> StartAsync(bool chicken = false)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (food, step) = chicken ? ("chicken thighs", "Bake the chicken until it's golden.") : ("bread flour", "Cover the dough and rest it for 20 minutes.");
        var recipe = await IdAsync(await api.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title = $"{(chicken ? "Baked chicken" : "Flatbread")} {Interlocked.Increment(ref number)}", servings = 4,
            ingredients = new object[] { new { quantity = 500.0, unit = "g", name = food, originalText = "500 g " + food }, new { quantity = 350.0, unit = "ml", name = "water", originalText = "350 ml water" } },
            method = new object[] { new { text = "Mix it all in a bowl." }, new { text = step, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 20 } }, new { text = "Serve it warm." } },
        }, Ct));
        var id = await IdAsync(await api.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, servings = 4 }, Ct));
        return ($"{fixture.BaseUrl}/mise/cook/sessions/{id}?step=2", id, recipe);
    }

    private static async Task<string> IdAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetString()!;
    }

    private static async Task ShootAsync(IPage page, string name)
    {
        if (Shots is null) return;
        await page.WaitForTimeoutAsync(350);
        await page.ScreenshotAsync(new() { Path = Path.Combine(Shots, name + ".png") });
    }

    private static Task WatchingAsync(IPage page) => page.WaitForFunctionAsync("() => document.documentElement.dataset.cookWatching === 'true'", null, new() { Timeout = 10_000 });

    private static async Task<IPage> OpenSheetAsync(IPage page, string prefix = "")
    {
        await page.ClickAsync(prefix.Length > 0 ? $"#{prefix}help-ask" : "#nav-help");
        await Expect(page.Locator("#cook-help-panel")).ToBeVisibleAsync();
        return page;
    }

    private static async Task FitsAsync(IPage page) => Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth && [...document.querySelectorAll('#cook-help, .panel')].every(e => e.scrollWidth <= e.clientWidth)"), "It scrolls sideways");

    [Fact]
    public async Task An_adult_turns_Lumen_on_from_the_step_they_are_cooking()
    {
        using var api = await fixture.ApiClientAsync("parent");
        await AgreeAsync(api, false);
        var (step, _, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, colorScheme: ColorScheme.Dark);
        await page.GotoAsync(step);
        await Expect(page.Locator("#nav-help")).ToHaveCountAsync(0);
        await FitsAsync(page);
        await ShootAsync(page, "0-turn-on-phone-dark");
        await page.ClickAsync("#help-turn-on");
        await Expect(page.Locator("#models-mise")).ToBeInViewportAsync();
        await ShootAsync(page, "0-settings-phone-dark");
        var yes = page.Locator("[id^='agree-mise-'][id$='-on']").First;
        await Expect(yes).Not.ToBeCheckedAsync();
        await yes.ClickAsync();
        await Expect(page.Locator("[id^='agree-mise-'][id$='-on']").First).ToBeCheckedAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await page.GotoAsync(step);
        await Expect(page.Locator("#nav-help")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task A_photo_is_looked_at_sent_and_answered(ColorScheme scheme)
    {
        var (step, id, recipe) = await StartAsync();
        var shade = scheme == ColorScheme.Dark ? "dark" : "light";
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, colorScheme: scheme);
        await page.GotoAsync(step);
        await WatchingAsync(page);
        // From the bar at the bottom, wherever the step is scrolled to, even on a small phone.
        foreach (var width in new[] { 320, 390 })
        {
            await page.SetViewportSizeAsync(width, 844);
            await FitsAsync(page);
            await ShootAsync(page, $"1-bar-{width}-{shade}");
            Assert.True(await page.EvaluateAsync<bool>("() => { const n = document.querySelector('.cook-nav'), r = [...n.querySelectorAll('.btn')].map(b => b.getBoundingClientRect()); return n.scrollWidth <= n.clientWidth && r.every((b, i) => i === 0 || b.left >= r[i - 1].right); }"));
        }

        // All steps and Lumen are in the middle of it, on the first step as well, which has nothing to go back to.
        const string OffCentre = "() => { const m = [...document.querySelectorAll('#all-steps, #nav-help')].map(b => b.getBoundingClientRect()); return Math.abs((m[0].left + m[1].right) / 2 - innerWidth / 2); }";
        Assert.InRange(await page.EvaluateAsync<double>(OffCentre), 0, 3);
        await page.GotoAsync(step.Replace("step=2", "step=1", StringComparison.Ordinal));
        Assert.InRange(await page.EvaluateAsync<double>(OffCentre), 0, 3);
        await ShootAsync(page, $"1-bar-first-{shade}");
        // Lumen's colour is on its mark alone: Next is still the brightest thing there.
        var violet = scheme == ColorScheme.Dark ? "rgb(155, 117, 255)" : "rgb(109, 63, 209)";
        await Expect(page.Locator("#nav-help svg")).ToHaveCSSAsync("color", violet);
        await Expect(page.Locator("#all-steps svg")).Not.ToHaveCSSAsync("color", violet);
        await page.GotoAsync(step);
        await WatchingAsync(page);
        await Expect(page.Locator(".cook-nav").GetByRole(AriaRole.Link, new() { Name = "Previous" })).ToBeVisibleAsync();
        await page.Locator(".cook-nav").GetByRole(AriaRole.Link, new() { Name = "Ask Lumen" }).ClickAsync();
        await Expect(page.Locator("#cook-help-panel")).ToBeVisibleAsync();
        await page.Locator("#cook-help-panel").GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await OpenSheetAsync(page);
        await FitsAsync(page);
        await ShootAsync(page, $"2-ask-phone-{shade}");

        var chooser = await page.RunAndWaitForFileChooserAsync(() => page.ClickAsync("#cook-help-take"));
        await chooser.SetFilesAsync(Photo);
        await Expect(page.Locator("#cook-help-send")).ToContainTextAsync("Goes to DeepSeek, in China");
        await Expect(page.Locator(".cook-help__photo")).ToHaveJSPropertyAsync("naturalWidth", 1280);
        Assert.Empty(fixture.Gateway.Asked);
        await FitsAsync(page);
        await ShootAsync(page, $"3-photo-phone-{shade}");

        await page.FillAsync("#cook-help-q", "Is this too wet?");
        await page.ClickAsync("#cook-help-exactly");
        await Expect(page.Locator(".cook-help__exact")).ToContainTextAsync("Is this too wet?");
        await Expect(page.Locator(".cook-help__exact")).ToContainTextAsync("(your photo, ");
        await FitsAsync(page);
        await ShootAsync(page, $"4-sent-phone-{shade}");
        Assert.Empty(fixture.Gateway.Asked);
        await page.ClickAsync("#cook-help-back");
        await Expect(page.Locator("#cook-help-q")).ToHaveValueAsync("Is this too wet?");
        await page.ClickAsync("#cook-help-go");
        await Expect(page.Locator(".cook-help__verdict")).ToHaveTextAsync("Too wet, easy to fix");
        Assert.Single(fixture.Gateway.Asked);
        await FitsAsync(page);
        await ShootAsync(page, $"5-answer-phone-{shade}");

        // Nothing's done until it's pressed.
        using var api = await fixture.ApiClientAsync("parent");
        Assert.DoesNotContain("Mix in the flour", await api.GetStringAsync("/mise/v1/cook-sessions/" + id, Ct));
        await page.GetByRole(AriaRole.Button, new() { Name = "Start the timer Mix in the flour" }).ClickAsync();
        await Expect(page.Locator(".cook-help__drafts")).ToContainTextAsync("Started");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save the note needed 1/2 cup more flour" }).ClickAsync();
        await Expect(page.Locator(".cook-help__drafts")).ToContainTextAsync("Saved");
        await page.Locator(".cook-help__drafts").ScrollIntoViewIfNeededAsync();
        await ShootAsync(page, $"6-accepted-phone-{shade}");
        Assert.Contains("Mix in the flour", await api.GetStringAsync("/mise/v1/cook-sessions/" + id, Ct));
        // For next time, beside the recipe: the recipe itself is as it was.
        Assert.Contains("needed 1/2 cup more flour", await api.GetStringAsync($"/mise/v1/recipes/{recipe}/notes", Ct));
        var its = System.Text.Json.Nodes.JsonNode.Parse(await api.GetStringAsync("/mise/v1/recipes/" + recipe, Ct))!.AsObject();
        Assert.Equal("needed 1/2 cup more flour", its["latestNote"]!["text"]!.GetValue<string>());
        its.Remove("latestNote");
        Assert.DoesNotContain("cup more flour", its.ToJsonString());
        // The cook behind the sheet has heard of its timer, and the sheet's still there.
        await Expect(page.Locator("#cook-live")).ToContainTextAsync("Mix in the flour");
        await Expect(page.Locator("#cook-help-panel")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task What_others_do_leaves_the_sheet_and_the_words_in_it()
    {
        var (step, id, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(step);
        await WatchingAsync(page);
        await OpenSheetAsync(page);
        await page.FillAsync("#cook-help-text", "It smells a bit");
        var before = await page.Locator("#cook-live").GetAttributeAsync("data-version");
        using (var api = await fixture.ApiClientAsync("parent")) (await api.PostAsJsonAsync($"/mise/v1/cook-sessions/{id}/timers:start", new { label = "Someone else's", minutes = 7 }, Ct)).EnsureSuccessStatusCode();
        await Expect(page.Locator("#cook-live")).Not.ToHaveAttributeAsync("data-version", before!);
        await Expect(page.Locator("#cook-help-panel")).ToBeVisibleAsync();
        await Expect(page.Locator("#cook-help-text")).ToHaveValueAsync("It smells a bit");
        await Expect(page.Locator("#cook-help-text")).ToBeFocusedAsync();

        await page.ClickAsync("#cook-help-whats-sent");
        await Expect(page.Locator(".cook-help__exact")).ToContainTextAsync("It smells a bit");
        await page.ClickAsync("#cook-help-back");
        await Expect(page.Locator("#cook-help-text")).ToHaveValueAsync("It smells a bit");

        // Asked elsewhere and still being answered: the answer comes in under what's being typed.
        var go = new TaskCompletionSource();
        fixture.Gateway.Does = (_, _) => new(Said("Sour, and meant to be"), Until: go.Task);
        var other = await page.Context.NewPageAsync();
        await other.GotoAsync(step);
        await OpenSheetAsync(other);
        await other.FillAsync("#cook-help-text", "Is it off?");
        await other.PressAsync("#cook-help-text", "Enter");
        await Expect(other.Locator(".cook-help__ask .cook-help__busy")).ToBeVisibleAsync();
        await page.ReloadAsync();
        await WatchingAsync(page);
        await OpenSheetAsync(page);
        await Expect(page.Locator("#cook-help-talk")).ToContainTextAsync("Lumen is looking");
        await page.FillAsync("#cook-help-text", "And another thing");
        go.SetResult();
        await Expect(page.Locator("#cook-help-talk")).ToContainTextAsync("Sour, and meant to be");
        await Expect(page.Locator("#cook-help-text")).ToHaveValueAsync("And another thing");
    }

    [Fact]
    public async Task Common_questions_are_a_tap_and_the_next_one_follows()
    {
        var (step, _, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(step);
        await OpenSheetAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "What should I look for?" }).ClickAsync();
        await Expect(page.Locator(".cook-help__verdict")).ToHaveCountAsync(1);
        await page.GetByRole(AriaRole.Button, new() { Name = "How wet is too wet?" }).ClickAsync();
        await Expect(page.Locator(".cook-help__verdict")).ToHaveCountAsync(2);
        Assert.Contains("asked_before", fixture.Gateway.Asked.Last().ToJsonString());
        await ShootAsync(page, "7-chat-phone-light");
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task Whether_chicken_is_cooked_is_for_a_thermometer(ColorScheme scheme)
    {
        var (step, _, _) = await StartAsync(chicken: true);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, colorScheme: scheme);
        await page.GotoAsync(step);
        await OpenSheetAsync(page);
        await page.SetInputFilesAsync("#cook-help-choose", Photo);
        await page.FillAsync("#cook-help-q", "Is the chicken cooked?");
        await page.ClickAsync("#cook-help-go");
        await Expect(page.Locator(".cook-help__answer")).ToContainTextAsync("thermometer");
        await Expect(page.Locator(".cook-help__answer")).ToContainTextAsync("75");
        Assert.Empty(fixture.Gateway.Asked);
        await ShootAsync(page, $"8-safety-phone-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task On_a_wide_screen_its_the_same_sheet(ColorScheme scheme)
    {
        var (step, _, _) = await StartAsync();
        var shade = scheme == ColorScheme.Dark ? "dark" : "light";
        var page = await fixture.SignInAsync("aubrey", colorScheme: scheme);
        await page.GotoAsync(step);
        await WatchingAsync(page);
        await page.Locator("#d-help-ask").ScrollIntoViewIfNeededAsync();
        await ShootAsync(page, $"9-card-wide-{shade}");
        await OpenSheetAsync(page, "d-");
        await page.SetInputFilesAsync("#cook-help-choose", Photo);
        await Expect(page.Locator(".cook-help__photo")).ToHaveJSPropertyAsync("complete", true);
        await ShootAsync(page, $"10-photo-wide-{shade}");
        await page.ClickAsync("#cook-help-go");
        await Expect(page.Locator(".cook-help__verdict")).ToBeVisibleAsync();
        await ShootAsync(page, $"11-answer-wide-{shade}");
    }

    [Fact]
    public async Task Without_JavaScript_its_a_page_of_plain_forms()
    {
        var (step, _, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: false, width: 390, height: 844);
        await page.GotoAsync(step);
        await page.ClickAsync("#nav-help");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Lumen");
        await page.SetInputFilesAsync("#cook-help-choose", Photo);
        await page.FillAsync("#cook-help-text", "Is this too wet?");
        await ShootAsync(page, "12-page-without-javascript");
        await page.ClickAsync("#cook-help-ask-go");
        await Expect(page.Locator("#cook-help-q")).ToHaveValueAsync("Is this too wet?");
        await page.ClickAsync("#cook-help-exactly");
        await Expect(page.Locator(".cook-help__exact")).ToContainTextAsync("Is this too wet?");
        await page.ClickAsync("#cook-help-back");
        await Expect(page.Locator("#cook-help-q")).ToHaveValueAsync("Is this too wet?");
        await page.ClickAsync("#cook-help-go");
        await Expect(page.Locator(".cook-help__verdict")).ToHaveTextAsync("Too wet, easy to fix");
        await ShootAsync(page, "13-answer-without-javascript");
        await page.GetByRole(AriaRole.Button, new() { Name = "Start the timer Mix in the flour" }).ClickAsync();
        await Expect(page.Locator(".cook-help__drafts")).ToContainTextAsync("Started");
        await page.ClickAsync("#help-back");
        await Expect(page).ToHaveURLAsync(new Regex(@"step=2$"));
        await Expect(page.Locator("#cook-live")).ToContainTextAsync("Mix in the flour");
    }

    [Fact]
    public async Task What_isnt_a_photo_is_refused_in_words()
    {
        var (step, _, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(step);
        await OpenSheetAsync(page);
        await page.FillAsync("#cook-help-text", "Still here");
        await page.SetInputFilesAsync("#cook-help-choose", new FilePayload { Name = "renamed.jpg", MimeType = "image/jpeg", Buffer = "not a photo at all"u8.ToArray() });
        await Expect(page.Locator("#cook-help .alert--error")).ToBeVisibleAsync();
        await Expect(page.Locator("#cook-help-text")).ToHaveValueAsync("Still here");
        await ShootAsync(page, "14-not-a-photo");
    }

    [Fact]
    public async Task A_model_that_cannot_look_takes_words_alone()
    {
        using var api = await fixture.ApiClientAsync("parent");
        (await api.PutAsJsonAsync("/v1/models/choices/mise", new { model = "blind" }, Ct)).EnsureSuccessStatusCode();
        try
        {
            await AsksInWordsAsync();
        }
        finally
        {
            (await api.PutAsJsonAsync("/v1/models/choices/mise", new { model = "" }, Ct)).EnsureSuccessStatusCode();
        }
    }

    private async Task AsksInWordsAsync()
    {
        var (step, _, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(step);
        await OpenSheetAsync(page);
        await Expect(page.Locator("#cook-help")).ToContainTextAsync("can't look at photos");
        await Expect(page.Locator("#cook-help-take")).ToHaveCountAsync(0);
        await page.FillAsync("#cook-help-text", "Too wet?");
        await page.ClickAsync("#cook-help-ask-go");
        await Expect(page.Locator(".cook-help__verdict")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task With_no_connection_off_or_not_allowed_its_not_in_the_bar()
    {
        var (step, _, _) = await StartAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(step);
        await Expect(page.Locator("#nav-help")).ToBeVisibleAsync();
        await page.Context.SetOfflineAsync(true);
        await Expect(page.Locator("#nav-help")).ToBeHiddenAsync();
        await page.Context.SetOfflineAsync(false);
        await Expect(page.Locator("#nav-help")).ToBeVisibleAsync();

        var child = await fixture.SignInAsync("child-ella", width: 390, height: 844);
        await child.GotoAsync(step);
        await Expect(child.Locator("#cook-live")).ToBeVisibleAsync();
        await Expect(child.Locator("#nav-help")).ToHaveCountAsync(0);

        using (var api = await fixture.ApiClientAsync("parent")) await AgreeAsync(api, false);
        await page.ReloadAsync();
        await Expect(page.Locator("#cook-live")).ToBeVisibleAsync();
        await Expect(page.Locator("#nav-help")).ToHaveCountAsync(0);
    }
}
