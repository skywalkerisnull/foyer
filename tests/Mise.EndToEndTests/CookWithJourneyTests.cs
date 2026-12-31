using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>
/// "Cook with…" on the start sheet opened from a recipe (no planned meal): choose a saved meal with this roast in it, untick one of
/// its vegetables, add a side, see one merged timeline, start, and cook every dish's steps in cook mode. Nothing is planned.
/// Under htmx and as plain GET forms.
/// </summary>
[Collection(E2eCollection.Name)]
public class CookWithJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_roast_from_its_recipe_is_cooked_with_a_saved_meals_dishes_and_a_side(bool javaScript)
    {
        var ct = TestContext.Current.CancellationToken;
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (roast, veg, gravy, side, dinner) = ($"Rib eye {tag}", $"Roast vegetables {tag}", $"Gravy {tag}", $"Yorkshire puddings {tag}", $"Roast rib eye dinner, peppercorn sauce {tag}");
        string roastId;
        using var api = await fixture.ApiClientAsync("parent");
        async Task<JsonNode> PostAsync(string url, object body)
        {
            var r = await api.PostAsJsonAsync(url, body, ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            Assert.True(r.IsSuccessStatusCode, text);
            return JsonNode.Parse(text)!;
        }

        var profiles = JsonNode.Parse(await api.GetStringAsync("mise/v1/roast-profiles", ct))!["profiles"]!.AsArray();
        var ribEye = profiles.First(p => p!["name"]!.GetValue<string>().StartsWith("Beef: rolled rib eye"))!["id"]!.GetValue<string>();
        roastId = (await PostAsync("mise/v1/recipes", new
        {
            title = roast, servings = 6, roastProfileId = ribEye,
            ingredients = new object[] { new { name = $"rib eye{tag}", quantity = 2.0, unit = "kg" } },
            method = new object[]
            {
                new { text = $"Out of the fridge {tag}", timing = new { kind = "STEP_TIMING_KIND_ROAST_GUIDE", roastStage = "ROAST_STAGE_BENCH" } },
                new { text = $"Into the oven {tag}", timing = new { kind = "STEP_TIMING_KIND_ROAST_GUIDE", roastStage = "ROAST_STAGE_OVEN" } },
                new { text = $"Carve {tag}" },
            },
        }))["id"]!.GetValue<string>();
        var vegId = (await PostAsync("mise/v1/recipes", new
        {
            title = veg, servings = 6,
            ingredients = new object[]
            {
                new { name = $"oil{tag}", quantity = 2.0, unit = "tbsp" },
                new { name = $"pumpkin{tag}", quantity = 500.0, unit = "g", pickGroup = "Vegetables", pickedByDefault = true },
                new { name = $"parsnip{tag}", quantity = 300.0, unit = "g", pickGroup = "Vegetables", pickedByDefault = true },
            },
            method = new object[] { new { text = $"Roast the vegetables {tag}", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 45 } } },
        }))["id"]!.GetValue<string>();
        var gravyId = (await PostAsync("mise/v1/recipes", new
        {
            title = gravy, servings = 6, ingredients = new[] { new { name = $"stock{tag}", quantity = 500.0, unit = "ml" } },
            method = new object[] { new { text = $"Simmer the gravy {tag}", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 10 } } },
        }))["id"]!.GetValue<string>();
        await PostAsync("mise/v1/recipes", new
        {
            title = side, servings = 6, ingredients = new[] { new { name = $"batter{tag}", quantity = 300.0, unit = "ml" } },
            method = new object[] { new { text = $"Bake the puddings {tag}", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 20 } } },
        });
        await PostAsync("mise/v1/saved-meals", new
        {
            name = dinner,
            dishes = new object[] { new { recipeId = roastId, course = "COURSE_MAIN" }, new { recipeId = vegId, course = "COURSE_SIDE" }, new { recipeId = gravyId, course = "COURSE_SIDE" } },
        });

        var page = await fixture.SignInAsync($"aubrey-with-{(javaScript ? "htmx" : "nojs")}", javaScript: javaScript, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{roastId}");
        await page.Locator("aside.recipe__aside a, .actionbar a", new() { HasTextString = "Start cooking" }).First.ClickAsync();
        var sheet = page.Locator("form.start-sheet");
        await Expect(sheet).ToBeVisibleAsync();
        await HtmxIdleAsync(page, javaScript);
        if (!javaScript) Assert.Equal($"/mise/recipes/{roastId}/prep", new Uri(page.Url).AbsolutePath);

        // Each change re-renders the sheet under htmx; without it a submit reloads the page with every choice kept.
        async Task ChangeAsync(Func<Task> act, bool submits = false)
        {
            if (javaScript) await page.RunAndWaitForResponseAsync(act, r => r.Url.Contains("/_prep-sheet", StringComparison.Ordinal));
            else
            {
                await act();
                if (submits) await page.WaitForLoadStateAsync(LoadState.Load);
            }
            await HtmxIdleAsync(page, javaScript);
        }

        // A long name and what's in it go onto more lines, never off the side of the phone.
        Assert.Equal("", await page.EvaluateAsync<string>("() => [...document.querySelectorAll('.start-sheet button, .start-sheet label')].filter(e => !(e.getBoundingClientRect().right <= innerWidth && e.scrollWidth <= e.clientWidth + 1)).map(e => e.outerHTML.slice(0, 200)).slice(0, 3).join(' ')"));
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } wide) await page.ScreenshotAsync(new() { Path = Path.Combine(wide, $"start-sheet-with-{javaScript}.png"), FullPage = true });

        await sheet.Locator("#kg").FillAsync("2");
        await ChangeAsync(() => sheet.Locator(".start-sheet__with-saved button", new() { HasTextString = dinner }).ClickAsync(), submits: true);
        var dishes = sheet.Locator(".start-sheet__with-dish");
        await Expect(dishes).ToHaveCountAsync(2);
        await Expect(dishes.Nth(0)).ToContainTextAsync(veg);
        await Expect(dishes.Nth(1)).ToContainTextAsync(gravy);
        await Expect(sheet.Locator(".start-sheet__with-saved button", new() { HasTextString = dinner })).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(sheet.Locator("#kg")).ToHaveValueAsync("2");

        // Untick the pumpkin: the vegetables' own pick group, ticked from the recipe's defaults.
        var vegDish = dishes.Filter(new() { HasTextString = veg });
        await Expect(vegDish.Locator($"input[value$=':pumpkin{tag}']")).ToBeCheckedAsync();
        await ChangeAsync(() => vegDish.Locator("label.check-line", new() { HasTextString = $"pumpkin{tag}" }).ClickAsync());

        // Add a side from the recipe picker.
        var picker = sheet.Locator("#with-add");
        await picker.Locator("summary").ClickAsync();
        if (javaScript)
        {
            await picker.Locator("input[type=search]").FillAsync(side);
            await ChangeAsync(() => picker.Locator("label.search-select__option", new() { HasTextString = side }).ClickAsync());
        }
        else
        {
            await picker.Locator("label.search-select__option", new() { HasTextString = side }).ClickAsync();
            await ChangeAsync(() => sheet.Locator("#with-add-go").ClickAsync(), submits: true);
        }

        await Expect(dishes).ToHaveCountAsync(3);
        await Expect(dishes.Nth(2)).ToContainTextAsync(side);
        await Expect(dishes.Filter(new() { HasTextString = veg }).Locator($"input[value$=':pumpkin{tag}']")).Not.ToBeCheckedAsync();
        if (!javaScript) await ChangeAsync(() => sheet.GetByRole(AriaRole.Button, new() { Name = "Update the times" }).ClickAsync(), submits: true);

        // Now, not at the usual time: from late afternoon it's too late for that.
        // After 6:30 pm the sheet starts on it, and choosing it again changes nothing.
        if (!await sheet.Locator("#when-now").IsCheckedAsync()) await ChangeAsync(() => sheet.Locator("label:has(#when-now)").ClickAsync());
        if (!javaScript) await ChangeAsync(() => sheet.GetByRole(AriaRole.Button, new() { Name = "Update the times" }).ClickAsync(), submits: true);
        var preview = sheet.Locator("#prep-preview");
        await Expect(preview).ToContainTextAsync("4 dishes, ready together");
        await Expect(preview.Locator(".start-needs h4")).ToHaveCountAsync(4);
        if (javaScript && Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots)
            await preview.Locator(".start-needs").ScreenshotAsync(new() { Path = Path.Combine(shots, "start-needs.png") });
        await Expect(preview.Locator(".cook-timeline")).ToContainTextAsync($"Bake the puddings {tag}");
        await Expect(preview.Locator(".cook-timeline")).ToContainTextAsync($"Roast the vegetables {tag}");
        await Expect(sheet.Locator("[role=alert]")).ToHaveCountAsync(0);

        // Removing a dish takes it out again.
        await ChangeAsync(() => dishes.Filter(new() { HasTextString = gravy }).GetByRole(AriaRole.Button, new() { Name = $"Remove {gravy}" }).ClickAsync(), submits: true);
        await Expect(dishes).ToHaveCountAsync(2);
        await Expect(preview).ToContainTextAsync("3 dishes, ready together");

        await sheet.GetByRole(AriaRole.Button, new() { Name = "Start cooking", Exact = true }).ClickAsync();
        if (!javaScript)
        {
            await Expect(page.Locator(".start-confirm h2")).ToHaveTextAsync("Ready to start");
            await Expect(page.Locator(".start-confirm")).ToContainTextAsync(side);
            await page.Locator(".start-confirm button", new() { HasTextString = "Start cooking" }).ClickAsync();
        }

        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath.StartsWith("/mise/cook/sessions/", StringComparison.Ordinal));
        var session = new Uri(page.Url).AbsolutePath;
        await page.GotoAsync(fixture.BaseUrl + session + "/steps");
        var main = page.Locator("main");
        await Expect(main).ToContainTextAsync($"Into the oven {tag}");
        await Expect(main).ToContainTextAsync($"Roast the vegetables {tag}");
        await Expect(main).ToContainTextAsync($"Bake the puddings {tag}");
        await Expect(main).Not.ToContainTextAsync($"Simmer the gravy {tag}");
        await page.GotoAsync(fixture.BaseUrl + session + "/ingredients");
        await Expect(main).ToContainTextAsync($"parsnip{tag}");
        await Expect(main).Not.ToContainTextAsync($"pumpkin{tag}");

        // Nothing was planned, and the cook is finished so it leaves no one "cooking now".
        var sessionId = session["/mise/cook/sessions/".Length..];
        await PostAsync($"mise/v1/cook-sessions/{sessionId}:join", new { });
        await PostAsync($"mise/v1/cook-sessions/{sessionId}:finish", new { });
        await page.Context.CloseAsync();
    }

    private static Task HtmxIdleAsync(IPage page, bool javaScript) => javaScript
        ? page.WaitForFunctionAsync("() => !document.querySelector('.htmx-request, .htmx-swapping, .htmx-settling')")
        : Task.CompletedTask;

    [Fact]
    public async Task A_dessert_offers_no_side_but_what_to_do_with_its_egg_whites()
    {
        var ct = TestContext.Current.CancellationToken;
        var tag = Guid.NewGuid().ToString("N")[..6];
        using var api = await fixture.ApiClientAsync("parent");
        async Task<string> RecipeAsync(object body)
        {
            var r = await api.PostAsJsonAsync("mise/v1/recipes", body, ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            Assert.True(r.IsSuccessStatusCode, text);
            return JsonNode.Parse(text)!["id"]!.GetValue<string>();
        }

        var gelato = await RecipeAsync(new
        {
            title = $"Gelato {tag}", servings = 4, course = "COURSE_DESSERT", makesQuantity = 2, makesUnit = "large tubs (709 ml)",
            ingredients = new object[] { new { name = "egg yolks", quantity = 7.0, unit = "" }, new { name = "milk", quantity = 600.0, unit = "ml" } },
            method = new object[]
            {
                new { text = "Freeze for 24 hours.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 1440, shortestMinutes = 1440, longestMinutes = 20160, waitPlace = "WAIT_PLACE_FREEZER", partName = "Fill the tubs" } },
                new { text = "Process it in the Ninja Creami." },
            },
        });
        var meringue = await RecipeAsync(new
        {
            title = $"Meringue {tag}", servings = 4, course = "COURSE_DESSERT",
            ingredients = new object[] { new { name = "egg whites", quantity = 7.0, unit = "" } }, method = new object[] { new { text = "Whisk." } },
        });

        var page = await fixture.SignInAsync("aubrey-eggs", width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{gelato}?servings=8");
        await Expect(page.Locator("#ingredients")).ToContainTextAsync("Makes 4 large tubs (709 ml)");
        await Expect(page.Locator(".recipe-eaters")).ToHaveCountAsync(0);
        await page.Locator("form.scale label", new() { HasText = "3" }).ClickAsync();
        await Expect(page.Locator("#ingredients")).ToContainTextAsync("Makes 6 large tubs (709 ml)");
        // Any other size is typed; the button is only for a browser without JavaScript.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Scale" })).ToHaveCountAsync(0);
        await page.Locator("form.scale").GetByText("Other", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#ingredients")).ToContainTextAsync("Makes 1 large tub (709 ml)");
        await page.Locator("form.scale #page-batches").FillAsync("1½");
        await Expect(page.Locator("#ingredients")).ToContainTextAsync("Makes 3 large tubs (709 ml)");
        // Start cooking is yellow, with a picture of what it's made in: read from the steps.
        await Expect(page.Locator(".recipe__equipment")).ToHaveTextAsync("Ice cream maker");
        await Expect(page.Locator(".actionbar a.btn--start")).ToHaveCSSAsync("background-color", "rgb(255, 211, 78)");
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } recipe) await page.ScreenshotAsync(new() { Path = Path.Combine(recipe, "recipe-start.png") });
        // Scrolling up a little anywhere brings the way back down, without going all the way to the top.
        var back = page.Locator(".way-back a");
        await page.EvaluateAsync("() => { const m = document.getElementById('main'), p = document.createElement('p'); p.style.cssText = 'height:2000px;flex:none'; m.append(p); }");
        async Task ScrollAsync(int by) => await page.EvaluateAsync("async by => { document.getElementById('main').scrollBy(0, by); for (let i = 0; i < 3; i++) await new Promise(requestAnimationFrame); }", by);
        await ScrollAsync(900);
        await Expect(page.Locator(".page-header")).Not.ToBeInViewportAsync();
        await Expect(back).Not.ToBeVisibleAsync();
        await ScrollAsync(-80);
        await Expect(back).ToBeVisibleAsync();
        await Expect(back).ToHaveTextAsync($"Gelato {tag}");
        await Expect(back).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("/mise/recipes$"));
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } up) await page.ScreenshotAsync(new() { Path = Path.Combine(up, "way-back.png") });
        await ScrollAsync(200);
        await Expect(back).Not.ToBeVisibleAsync();
        await ScrollAsync(-3000);
        await Expect(page.Locator(".page-header")).ToBeInViewportAsync();
        await Expect(back).Not.ToBeVisibleAsync();
        // What's chosen here is what the start sheet opens with.
        await page.Locator(".actionbar a.btn--start").ClickAsync();
        await Expect(page.Locator("form.start-sheet")).ToContainTextAsync("Makes 3 large tubs (709 ml), serves 6.");
        await Expect(page.Locator("form.start-sheet #batches")).ToHaveValueAsync("1½");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{gelato}/prep?makes=recipe");
        var sheet = page.Locator("form.start-sheet");
        await Expect(sheet.Locator("#with-add, .start-sheet__with")).ToHaveCountAsync(0);
        // It says what it makes, so it's whole batches: no people to tick, and two batches is twice everything.
        await Expect(sheet.Locator("[name=eater], #servings")).ToHaveCountAsync(0);
        await sheet.Locator("label:has(#makes-2)").ClickAsync();
        await Expect(sheet).ToContainTextAsync("Makes 4 large tubs (709 ml), serves 8.");
        await Expect(sheet.Locator(".start-sheet__left")).ToContainTextAsync("You'll have 14 egg whites left");
        await sheet.Locator("label:has(#makes-1)").ClickAsync();
        await Expect(sheet.Locator("#prep-preview")).ToContainTextAsync("Makes 2 large tubs (709 ml)");
        var left = sheet.Locator(".start-sheet__left");
        await Expect(left).ToContainTextAsync("You'll have 7 egg whites left");
        Assert.True(await page.EvaluateAsync<bool>("() => [...document.querySelectorAll('.start-sheet__left a')].every(e => e.getBoundingClientRect().right <= innerWidth)"));
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "start-sheet-eggs.png"), FullPage = true });

        // Turned on for this recipe in the editor, the side picker is there.
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{gelato}/edit");
        await Expect(page.Locator("#makes")).ToHaveValueAsync("2");
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } edit) await page.ScreenshotAsync(new() { Path = Path.Combine(edit, "recipe-edit-sides.png"), FullPage = true });
        await page.Locator(".recipe-advanced > summary").ClickAsync();
        await page.Locator("#sides").SelectOptionAsync("1");
        await page.Locator("#equipment").SelectOptionAsync(new SelectOptionValue { Label = "Mixer" });
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } advanced) { await page.Locator(".recipe-advanced").ScrollIntoViewIfNeededAsync(); await page.ScreenshotAsync(new() { Path = Path.Combine(advanced, "recipe-advanced.png") }); }
        await page.GetByRole(AriaRole.Button, new() { Name = "Save recipe" }).ClickAsync();
        await page.WaitForURLAsync($"**/mise/recipes/{gelato}");
        // What's chosen by hand wins over what the steps say, and is kept.
        await Expect(page.Locator(".recipe__equipment")).ToHaveTextAsync("Mixer");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{gelato}/prep");
        await Expect(page.Locator("#with-add")).ToBeVisibleAsync();

        await page.Locator(".start-sheet__left a", new() { HasTextString = $"Meringue {tag}" }).ClickAsync();
        await page.WaitForURLAsync($"**/mise/recipes/{meringue}");
    }

    [Fact]
    public async Task Starter_recipes_are_ticked_and_become_our_own()
    {
        var page = await fixture.SignInAsync("aubrey-starters", width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/new");
        await page.GetByRole(AriaRole.Link, new() { Name = "Or start with some of ours" }).ClickAsync();
        await page.WaitForURLAsync("**/mise/recipes/starters");
        await Expect(page.Locator("#starter-chocolate-gelato")).ToBeVisibleAsync();
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "starters.png"), FullPage = true });
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
        await page.Locator("label[for=starter-strawberry-sorbet]").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add to our recipes" }).ClickAsync();
        await page.WaitForURLAsync("**/mise/recipes");
        await page.GetByRole(AriaRole.Link, new() { NameString = "Strawberry sorbet" }).First.ClickAsync();
        await Expect(page.Locator(".recipe__equipment")).ToHaveTextAsync("Ice cream maker");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/starters");
        await Expect(page.Locator("#starter-strawberry-sorbet")).ToBeDisabledAsync();
    }
}
