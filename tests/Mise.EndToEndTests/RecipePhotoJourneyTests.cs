using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Photos on recipes and their steps (ADR-0015): taken or chosen, seen where the recipe is, and beside the step while cooking. MISE_SHOTS keeps a picture of each size.</summary>
[Collection(E2eCollection.Name)]
public class RecipePhotoJourneyTests(E2eFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FilePayload Photo => new() { Name = "IMG_0001.jpg", MimeType = "image/jpeg", Buffer = TestPhotos.WithPlace(TestPhotos.Dough(2400, 1800)) };

    private static async Task<string> IdAsync(HttpResponseMessage answer)
    {
        answer.EnsureSuccessStatusCode();
        return (await answer.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetString()!;
    }

    /// <summary>A flatbread of three steps, with a photo of the dish and of the second step when asked for.</summary>
    private async Task<(string Id, string Title)> RecipeAsync(bool photos = false)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var title = $"Flatbread {Guid.NewGuid().ToString("N")[..6]}";
        var id = await IdAsync(await api.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title, servings = 4, ingredients = new object[] { new { quantity = 500.0, unit = "g", name = "bread flour", originalText = "500 g bread flour" } },
            method = new object[] { new { text = "Mix the flour and water." }, new { text = "Rest the dough until it has doubled.", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 20 } }, new { text = "Cook it in a hot pan." } },
        }, Ct));
        foreach (var step in photos ? new[] { 0, 2 } : [])
            await IdAsync(await api.PostAsJsonAsync($"/mise/v1/recipes/{id}/photos", new { content = TestPhotos.Dough(1600, 1200), stepNumber = step }, Ct));
        return (id, title);
    }

    private async Task<string> CookAsync(string recipe)
    {
        using var api = await fixture.ApiClientAsync("parent");
        return $"{fixture.BaseUrl}/mise/cook/sessions/{await IdAsync(await api.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, servings = 4 }, Ct))}";
    }

    private static Task LoadedAsync(ILocator picture) => Expect(picture).ToHaveJSPropertyAsync("complete", true);

    private static async Task ShootAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is not { Length: > 0 } shots) return;
        await page.WaitForTimeoutAsync(350);
        await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"photos-{name}.png") });
    }

    private static async Task NotSidewaysAsync(IPage page) => Assert.False(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth > innerWidth + 1"), "The page is wider than the screen.");

    [Theory]
    [InlineData(390, 844, ColorScheme.Light)]
    [InlineData(390, 844, ColorScheme.Dark)]
    [InlineData(320, 640, ColorScheme.Light)]
    [InlineData(1180, 820, ColorScheme.Light)]
    [InlineData(1180, 820, ColorScheme.Dark)]
    [InlineData(1440, 900, ColorScheme.Light)]
    [InlineData(1440, 900, ColorScheme.Dark)]
    public async Task They_are_seen_wherever_the_recipe_is(int width, int height, ColorScheme scheme)
    {
        var (id, title) = await RecipeAsync(photos: true);
        var (plain, _) = await RecipeAsync();
        var at = $"{width}x{height}-{(scheme == ColorScheme.Dark ? "dark" : "light")}";
        var page = await fixture.SignInAsync("aubrey", width: width, height: height, colorScheme: scheme);

        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes?q={Uri.EscapeDataString(title)}");
        await LoadedAsync(page.Locator($"a[href='/mise/recipes/{id}'] .photo-thumb img"));
        await NotSidewaysAsync(page);
        await ShootAsync(page, $"list-{at}");

        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator(".recipe-photos__main img")).ToBeVisibleAsync();
        await Expect(page.Locator(".method li:nth-child(2) .photo-link img, ol li:nth-child(2) .photo-link img").First).ToHaveCountAsync(1);
        await NotSidewaysAsync(page);
        await ShootAsync(page, $"recipe-{at}");
        await page.ClickAsync(".recipe-photos__main");
        await Expect(page.Locator("#photo-panel .photo-large img")).ToBeVisibleAsync();
        await ShootAsync(page, $"large-{at}");

        // One without a photo has no box where it would be.
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{plain}");
        await Expect(page.Locator("h1")).ToBeVisibleAsync();
        await Expect(page.Locator("[data-photo-box], .recipe-photos")).ToHaveCountAsync(0);
        await page.ClickAsync("#add-photo");
        await Expect(page.Locator("#photo-panel")).ToBeVisibleAsync();
        await ShootAsync(page, $"add-{at}");

        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/edit");
        await page.Locator("#steps-editor").EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await NotSidewaysAsync(page);
        var press = (await page.Locator("label:has(#step-1-photo)").BoundingBoxAsync())!;
        Assert.True(press.Height >= 44 && press.Width >= 44, $"\"Add photo\" is {press.Width} by {press.Height}.");
        await ShootAsync(page, $"editor-{at}");
    }

    [Theory]
    [InlineData(1180, 820, ColorScheme.Light)]
    [InlineData(1180, 820, ColorScheme.Dark)]
    [InlineData(1440, 900, ColorScheme.Light)]
    public async Task On_the_board_the_step_its_photo_whats_next_and_a_timer_are_in_view_together(int width, int height, ColorScheme scheme)
    {
        var cook = await CookAsync((await RecipeAsync(photos: true)).Id);
        var page = await fixture.SignInAsync("aubrey", width: width, height: height, colorScheme: scheme);
        await page.GotoAsync(cook + "?step=2");
        await page.ClickAsync("#d-timer-2");
        await Expect(page.Locator(".cook-rings .timer--ring")).ToBeVisibleAsync();
        await LoadedAsync(page.Locator(".cook-board .cook-photos img"));
        foreach (var what in new[] { ".cook-current__text", ".cook-board .cook-photos img", ".cook-upnext", ".cook-rings .ring", "#d-prev", "#d-next" })
        {
            var box = await CookTabletJourneyTests.BoxAsync(page.Locator(what));
            Assert.True(box.Y >= 0 && box.X >= 0 && box.Y + box.Height <= height && box.X + box.Width <= width, $"{what} isn't all in view.");
        }

        await ShootAsync(page, $"board-{width}x{height}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        await page.ClickAsync(".cook-board .cook-photos a.photo-link");
        await Expect(page.Locator("#photo-panel .photo-large img")).ToBeVisibleAsync();
        // Only to look at from here.
        await Expect(page.Locator("#photo-panel .photo-remove")).ToHaveCountAsync(0);
        await page.Locator("#photo-panel button[aria-label=Close]").ClickAsync();
        await Expect(page.Locator(".cook-rings .timer--ring")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task A_photo_is_added_to_the_step_while_cooking_without_leaving_it(ColorScheme scheme)
    {
        var (id, _) = await RecipeAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, colorScheme: scheme);
        await page.GotoAsync(await CookAsync(id) + "?step=2");
        await page.EvaluateAsync("() => { window.stayed = true; }");
        await page.ClickAsync("#add-photo");
        await page.SetInputFilesAsync("#photo-choose", Photo);
        await Expect(page.Locator(".cook-phone .cook-photos img")).ToBeVisibleAsync();
        await Expect(page.Locator("#photo-panel")).ToBeHiddenAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => window.stayed === true"));
        await LoadedAsync(page.Locator(".cook-phone .cook-photos img"));
        await ShootAsync(page, $"step-390x844-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator("a.photo-link")).ToHaveCountAsync(1);
        await Expect(page.Locator(".recipe-photos")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Finishing_offers_a_photo_and_keeps_whats_been_typed()
    {
        var (id, _) = await RecipeAsync();
        var cook = await CookAsync(id);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(cook + "/finish?step=3");
        await page.FillAsync("textarea[name=note], input[name=note]", "A little more salt");
        await page.ClickAsync("#photo-of-it");
        await page.SetInputFilesAsync("#photo-choose", Photo);
        await Expect(page.Locator("#photo-panel")).ToBeHiddenAsync();
        await Expect(page.Locator("textarea[name=note], input[name=note]")).ToHaveValueAsync("A little more salt");
        await ShootAsync(page, "finish-390x844");
        await page.ClickAsync("#finish");
        await Expect(page.Locator("#cook-finished")).ToBeVisibleAsync();
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator(".recipe-photos__main img")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_slow_photo_says_its_going_and_is_sent_once()
    {
        var (id, _) = await RecipeAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        var (sent, go) = (0, new TaskCompletionSource());
        await page.RouteAsync($"**/mise/recipes/{id}/photos", async route =>
        {
            Interlocked.Increment(ref sent);
            await go.Task;
            await route.ContinueAsync();
        });
        await page.ClickAsync("#add-photo");
        await page.SetInputFilesAsync("#photo-choose", Photo);
        await Expect(page.Locator(".photo-busy")).ToBeVisibleAsync();
        await ShootAsync(page, "sending-390x844");
        await page.EvaluateAsync("() => document.querySelector('[data-photo-form]').requestSubmit()");
        go.SetResult();
        await Expect(page.Locator(".recipe-photos__main img")).ToBeVisibleAsync();
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task In_the_editor_a_steps_photo_moves_with_it_and_stays_when_the_step_goes()
    {
        var (id, title) = await RecipeAsync();
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/edit");
        await page.FillAsync("#title", title + " typed");
        await page.SetInputFilesAsync("#step-2-photo", Photo);
        await Expect(page.Locator("li.steps-editor__row:nth-child(2) img[data-photo]")).ToHaveCountAsync(1);
        await Expect(page.Locator("#title")).ToHaveValueAsync(title + " typed");

        await page.GetByRole(AriaRole.Button, new() { Name = "Move step 2 up" }).ClickAsync();
        await Expect(page.Locator("li.steps-editor__row:nth-child(1) img[data-photo]")).ToHaveCountAsync(1);
        await page.FillAsync("#step-1", "Rest it somewhere warm.");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title + " typed");
        await Expect(page.Locator("li:has(a.photo-link)", new() { HasTextString = "Rest it somewhere warm." })).ToHaveCountAsync(1);

        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/edit");
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete step 1" }).ClickAsync();
        await Expect(page.Locator("#step-photo-stays")).ToBeVisibleAsync();
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator(".recipe-photos__main img")).ToBeVisibleAsync();
        await Expect(page.Locator(".alert", new() { HasTextString = "with the photos of the dish now" })).ToBeVisibleAsync();
    }

    /// <summary>Steps added, moved and removed and not saved yet: a photo is still of the step it was pressed at.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_photo_is_of_the_step_it_was_pressed_at_whatever_was_moved_before_saving(bool javaScript, bool saved)
    {
        var (id, title) = await RecipeAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: javaScript, width: 320, height: 640);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/edit");
        await page.FillAsync("#step-4", "Eat it hot.");
        await page.GetByRole(AriaRole.Button, new() { Name = "Move step 4 up" }).ClickAsync();
        await Expect(page.Locator("#step-3")).ToHaveValueAsync("Eat it hot.");
        // Not in the recipe yet, so there's nothing for a photo to be of.
        await Expect(page.Locator("#step-3-photo")).ToHaveCountAsync(0);
        await Expect(page.GetByText("Save the recipe first to add photos to new steps.")).ToHaveCountAsync(1);
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete step 1" }).ClickAsync();
        await Expect(page.Locator("#step-1")).ToHaveValueAsync("Rest the dough until it has doubled.");
        await Expect(page.Locator("#step-3")).ToHaveValueAsync("Cook it in a hot pan.");

        await page.SetInputFilesAsync("#step-3-photo", Photo);
        if (!javaScript) await page.ClickAsync("#step-3-send");
        await Expect(page.Locator("li.steps-editor__row:nth-child(3) img[data-photo]")).ToHaveCountAsync(1);
        await Expect(page.Locator("#steps-editor img[data-photo]")).ToHaveCountAsync(1);
        await NotSidewaysAsync(page);
        if (javaScript) await page.Locator("#steps-editor").EvaluateAsync("e => e.scrollIntoView({ block: 'start' })"); else await page.Locator("#step-3").HoverAsync();
        // The chips and the buttons beside each other, never one on another.
        foreach (var row in await page.Locator("li.steps-editor__row").AllAsync())
        {
            var actions = (await row.Locator(".steps-editor__actions").BoundingBoxAsync())!;
            foreach (var chip in await row.Locator(".rule:visible").AllAsync())
            {
                var box = (await chip.BoundingBoxAsync())!;
                Assert.True(box.Y + box.Height <= actions.Y || box.X + box.Width <= actions.X, "A chip is under the buttons.");
                Assert.InRange(box.Height, 1, 36);
            }
        }

        await ShootAsync(page, $"editor-moved-320x640-{(javaScript ? "script" : "without-script")}");
        if (saved)
        {
            await page.ClickAsync("button:has-text('Save recipe')");
            await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        }

        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator("li:has(a.photo-link)", new() { HasTextString = "Cook it in a hot pan." })).ToHaveCountAsync(1);
        await Expect(page.Locator("a.photo-link")).ToHaveCountAsync(1);
        await Expect(page.Locator(".recipe-photos")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Somebody_elses_change_never_puts_a_photo_on_another_step()
    {
        var (id, title) = await RecipeAsync();
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/edit");
        using var api = await fixture.ApiClientAsync("parent");
        (await api.PutAsJsonAsync($"/mise/v1/recipes/{id}", new { title, servings = 4, method = new[] { new { text = "Weigh it all out." }, new { text = "Mix the flour and water." }, new { text = "Cook it on a griddle." } } }, Ct)).EnsureSuccessStatusCode();
        await page.SetInputFilesAsync("#step-3-photo", Photo);
        await Expect(page.Locator("#step-photo-error")).ToContainTextAsync("Somebody else has changed this recipe");
        await page.SetInputFilesAsync("#step-1-photo", Photo);
        await Expect(page.Locator("li.steps-editor__row:nth-child(1) img[data-photo]")).ToHaveCountAsync(1);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator("li:has(a.photo-link)", new() { HasTextString = "Mix the flour and water." })).ToHaveCountAsync(1);
        await Expect(page.Locator("a.photo-link, .recipe-photos")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Without_a_connection_no_picture_is_broken_and_adding_says_why_not()
    {
        var (id, _) = await RecipeAsync(photos: true);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.RouteAsync("**/mise/recipe-photos/**", route => route.AbortAsync());
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator(".recipe-photos__main")).ToBeHiddenAsync();
        await page.Context.SetOfflineAsync(true);
        await page.ClickAsync("#add-photo");
        await Expect(page.GetByText("Adding a photo needs a connection.")).ToBeVisibleAsync();
        await Expect(page.Locator("#photo-panel")).ToHaveCountAsync(0);
        await page.Context.SetOfflineAsync(false);
    }

    [Fact]
    public async Task It_all_works_without_script()
    {
        var (id, title) = await RecipeAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: false, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        foreach (var caption in new[] { "First", "Second" })
        {
            await page.ClickAsync("#add-photo");
            await page.FillAsync("#photo-caption", caption);
            await page.SetInputFilesAsync("#photo-choose", Photo);
            await ShootAsync(page, "add-without-script");
            await page.ClickAsync("button:has-text('Add the photo')");
            await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        }

        await Expect(page.Locator(".recipe-photos__main img")).ToHaveAttributeAsync("alt", "First");
        await page.ClickAsync(".photo-row a.photo-link");
        await page.ClickAsync("button:has-text('Make it the main photo')");
        await Expect(page.Locator(".recipe-photos__main img")).ToHaveAttributeAsync("alt", "Second");

        // For a step, from the editor.
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/edit");
        await page.SetInputFilesAsync("#step-1-photo", Photo);
        await page.ClickAsync("#step-1-send");
        await Expect(page.Locator("li.steps-editor__row:nth-child(1) img[data-photo]")).ToHaveCountAsync(1);
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("li a.photo-link img[alt='How step 1 should look']")).ToHaveCountAsync(1);

        // Removing asks first.
        await page.ClickAsync(".recipe-photos__main");
        await Expect(page.Locator("button:has-text('Yes, remove it')")).ToBeHiddenAsync();
        await page.ClickAsync(".photo-remove > summary");
        await page.ClickAsync("button:has-text('Yes, remove it')");
        await Expect(page.Locator(".recipe-photos__main img")).ToHaveAttributeAsync("alt", "First");
    }

    /// <summary>As when the disk or the server the pictures are on has gone away.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_the_pictures_cant_be_reached_the_recipe_is_all_there_and_adding_one_says_so(bool script)
    {
        var (id, title) = await RecipeAsync(photos: true);
        var page = await fixture.SignInAsync("parent-photos-away", javaScript: script, width: 390, height: 844);
        Folders.Shut(fixture.Files);
        try
        {
            await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = title, Level = 1 })).ToBeVisibleAsync();
            await Expect(page.GetByText("Rest the dough until it has doubled.")).ToBeVisibleAsync();
            // No broken picture where there would have been one. A step's is only asked for when it's nearly on the screen.
            await page.GetByText("Rest the dough until it has doubled.").ScrollIntoViewIfNeededAsync();
            if (script) await Expect(page.Locator("main img[src*='/recipe-photos/']:visible")).ToHaveCountAsync(0);
            await ShootAsync(page, $"away-{(script ? "script" : "plain")}");

            await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/photos/add");
            await page.Locator("input[type=file]").First.SetInputFilesAsync(Photo);
            if (!script) await page.Locator("form[action$='/photos'] button[type=submit]").ClickAsync();
            await Expect(page.GetByText("Photos can't be kept just now.")).ToBeVisibleAsync();
            await ShootAsync(page, $"away-adding-{(script ? "script" : "plain")}");
        }
        finally
        {
            Folders.Open(fixture.Files);
        }

        // Once they're there again, so are the pictures.
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator("main img[src*='/recipe-photos/']:visible").First).ToBeVisibleAsync();
    }
}
