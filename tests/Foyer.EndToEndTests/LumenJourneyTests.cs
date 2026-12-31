using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>ADR-0011, as someone meets it: from any page, with JavaScript or without.</summary>
public class LumenJourneyTests(Services services, Browser browser)
{
    private async Task<IPage> SignInAsync(Arrangement foyer, bool script, int width = 390)
    {
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = width, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#me")).ToBeVisibleAsync();
        return page;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Lumen_is_turned_on_asked_and_told_yes(bool script, bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Arrangement.WithLumen);
        var page = await SignInAsync(foyer, script);
        var ask = page.GetByRole(AriaRole.Link, new() { Name = "Ask Lumen" });
        await page.GotoAsync(foyer.Address + "alpha/plan");
        await Expect(ask).ToBeVisibleAsync();

        // An adult turns it on for one part, told who hears.
        await page.GotoAsync(foyer.Address + "settings/at/models");
        await page.Locator("#models-alpha .sent summary").ClickAsync();
        await Expect(page.GetByText("Lets Lumen look things up in Alpha")).ToBeVisibleAsync();
        await Expect(page.Locator("#models select")).ToHaveCountAsync(0);
        foreach (var width in new[] { 320, 390 })
        {
            await page.SetViewportSizeAsync(width, 844);
            Assert.False(await page.EvaluateAsync<bool>("document.getElementById('main').scrollWidth > document.getElementById('main').clientWidth"));
        }

        var row = page.Locator("[id='agree-alpha-0']");
        await Expect(row).ToContainTextAsync("Sends to Nobody Pty Ltd");
        await row.GetByRole(AriaRole.Switch).CheckAsync();
        if (!script) await row.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(row.GetByRole(AriaRole.Switch)).ToBeCheckedAsync();
        await Task.Delay(script ? 3000 : 500, TestContext.Current.CancellationToken);

        var (first, last) = (new TaskCompletionSource(), new TaskCompletionSource());
        foyer.Gateway.Does = (_, found) => found switch
        {
            0 => new("Looking at the notes", [("read_notes", new { })], Until: first.Task),
            1 => new(Asks: [("add_note", new { text = "Roast at six" })]),
            _ => new("**Nothing yet.** Shall I add it to [the plan](/alpha/plan)? <b>x</b> ![p](https://evil.example/p.png)", Until: last.Task),
        };
        await page.GotoAsync(foyer.Address + "alpha/plan");
        const string Violet = "rgb(109, 63, 209)";
        await Expect(ask).ToHaveCSSAsync("color", Violet);
        // As a page of its own here. Over another page it's Opened_over_the_page_…
        await page.GotoAsync(foyer.Address + "lumen?from=alpha");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true })).ToHaveCSSAsync("background-color", Violet);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "What's for dinner?" })).ToBeVisibleAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Only you can read your conversations.");
        await page.GetByText("About Lumen").ClickAsync();
        await Expect(page.GetByText("is sent to Nobody Pty Ltd")).ToBeVisibleAsync();
        // Nothing said, nothing asked.
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await Expect(page.Locator("#lumen-wrong")).ToHaveTextAsync("Ask something.");
        await page.GetByLabel("What would you like to know?").FillAsync("Is dinner in the notes?");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/lumen/[0-9a-f-]{36}$"));
        await Expect(page.Locator(".asked")).ToContainTextAsync("Is dinner in the notes?");
        Assert.DoesNotContain("dinner", page.Url);

        // As it's written, by itself or on asking.
        async Task SeeAsync(string words)
        {
            var answer = page.Locator("#answer");
            for (var i = 0; !script && i < 20 && !(await answer.InnerTextAsync()).Contains(words, StringComparison.Ordinal); i++)
            {
                await Task.Delay(200);
                if (await answer.GetByRole(AriaRole.Link, new() { Name = "See if it's finished" }).IsVisibleAsync()) await answer.GetByRole(AriaRole.Link, new() { Name = "See if it's finished" }).ClickAsync();
            }

            await Expect(answer).ToContainTextAsync(words);
        }

        await SeeAsync("Looking");
        first.SetResult();
        await SeeAsync("Read the notes");
        // It goes on while they're elsewhere.
        var talk = page.Url;
        await page.GotoAsync(foyer.Address + "alpha/notes");
        last.SetResult();
        await page.GotoAsync(foyer.Address + "lumen");
        await page.GetByRole(AriaRole.Link, new() { Name = "Is dinner in the notes?" }).ClickAsync();
        await SeeAsync("Nothing yet. Shall I add it");
        Assert.Equal(talk, page.Url);
        await Expect(page.Locator("#answer strong")).ToHaveTextAsync("Nothing yet.");
        await Expect(page.Locator("#answer .md")).ToContainTextAsync("<b>x</b>");
        Assert.Equal(0, await page.Locator("#answer img").CountAsync());

        await Expect(page.Locator("#answer .said-by")).ToHaveCSSAsync("border-left-color", Violet);

        // The change is theirs to make.
        await Expect(page.Locator(".draft")).ToContainTextAsync("Text: “Roast at six”");
        await page.GetByRole(AriaRole.Button, new() { Name = "Do it" }).ClickAsync();
        await Expect(page.Locator(".draft .came")).ToHaveTextAsync("Done.");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Do it" })).ToHaveCountAsync(0);
        if (script) await Expect(page.Locator(".draft")).ToBeInViewportAsync();
        await page.Locator("#answer a", new() { HasText = "the plan" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(foyer.Address + "alpha/plan");
        await page.GotoAsync(foyer.Address + "alpha/notes");
        await Expect(page.Locator("main")).ToContainTextAsync("Roast at six");
        await page.GotoAsync(foyer.Address + "assistants");
        await Expect(page.Locator("#done")).ToContainTextAsync("Lumen, Alpha");

        // One whose part has words of its own for some of it still shows the rest under them. Changed since, it's shown again and not done.
        foyer.Gateway.Does = (_, found) => found == 0 ? new(Asks: [("shout", new { text = "come and eat" })]) : new("Shall I?");
        await page.GotoAsync(talk);
        await page.GetByLabel("Ask something else").FillAsync("Call them");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await SeeAsync("Shout “come and eat” after 1 notes.\nText: “come and eat”");
        await using (var data = Npgsql.NpgsqlDataSource.Create(foyer.Database))
        await using (var more = data.CreateCommand("INSERT INTO alpha.notes (text) VALUES ('Another')")) await more.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await page.GetByRole(AriaRole.Button, new() { Name = "Do it" }).ClickAsync();
        await Expect(page.Locator("#answer .draft").First.Locator(".came")).ToContainTextAsync("If there's a new one below");
        await Expect(page.Locator("#answer .draft").Last).ToContainTextAsync("after 2 notes.");
        if (script) await Expect(page.Locator("#answer .draft").Last).ToBeInViewportAsync();
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is { } shots && script && !split) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "draft-again.png"), FullPage = true });
        await page.GetByRole(AriaRole.Button, new() { Name = "Do it" }).ClickAsync();
        await Expect(page.Locator("#answer .draft").Last.Locator(".came")).ToHaveTextAsync("Done.");

        // The gateway goes: it says so, and can be asked again.
        await page.GotoAsync(talk);
        foyer.Gateway.Does = (_, _) => new(Down: true);
        await page.GetByLabel("Ask something else").FillAsync("And on Monday?");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await SeeAsync("The model can't be reached just now.");
        foyer.Gateway.Does = (_, _) => new("Leftovers.");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask again" }).ClickAsync();
        await SeeAsync("Leftovers.");

        await page.GetByText("Delete this conversation").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete it" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(foyer.Address + "lumen");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Is dinner in the notes?");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (System.Net.HttpStatusCode)(await page.GotoAsync(talk))!.Status);
    }

    /// <summary>ADR-0022: the same page, over the one they're on.</summary>
    [Theory]
    [InlineData(320, false)]
    [InlineData(390, true)]
    [InlineData(1440, false)]
    public async Task Opened_over_the_page_its_turned_on_and_asked_there(int width, bool dark)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Arrangement.WithLumen);
        var page = await SignInAsync(foyer, true, width);
        if (dark) await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await page.GotoAsync(foyer.Address + "alpha/plan");
        var ask = page.GetByRole(AriaRole.Link, new() { Name = "Ask Lumen" });
        var over = page.GetByRole(AriaRole.Dialog, new() { Name = "Lumen" });
        await ask.ClickAsync();
        await Expect(over.GetByRole(AriaRole.Heading, new() { Name = "records to Nobody Pty Ltd?" })).ToBeVisibleAsync();
        await Expect(page).ToHaveURLAsync(foyer.Address + "alpha/plan");
        Assert.Empty(foyer.Gateway.Asked);

        // Escape, Back and Close each put them where they were.
        await page.Keyboard.PressAsync("Escape");
        await Expect(over).ToHaveCountAsync(0);
        await Expect(ask).ToBeFocusedAsync();
        await ask.ClickAsync();
        await Expect(over).ToBeVisibleAsync();
        await page.GoBackAsync();
        await Expect(over).ToHaveCountAsync(0);
        await Expect(page).ToHaveURLAsync(foyer.Address + "alpha/plan");
        await ask.ClickAsync();
        await over.GetByRole(AriaRole.Button, new() { Name = "Turn it on" }).ClickAsync();
        var box = over.GetByLabel("What would you like to know?");
        await Expect(box).ToBeVisibleAsync();
        await Expect(over).ToContainTextAsync("Answering from Alpha");

        await over.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await Expect(over.Locator("#lumen-wrong")).ToHaveTextAsync("Ask something.");
        foyer.Gateway.Does = (_, _) => new("Roast. See [the notes](/alpha/notes).");
        await box.FillAsync("What's on?");
        await over.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await Expect(over.Locator("#answer")).ToContainTextAsync("Roast.");
        await Expect(page).ToHaveURLAsync(foyer.Address + "alpha/plan");
        Assert.False(await page.EvaluateAsync<bool>("document.getElementById('lumen-over').scrollWidth > document.getElementById('lumen-over').clientWidth"));
        // One of theirs is opened there too, and a page of a part's closes it.
        await over.GetByRole(AriaRole.Link, new() { Name = "Conversations", Exact = true }).ClickAsync();
        await over.GetByRole(AriaRole.Link, new() { Name = "What's on?" }).ClickAsync();
        await over.GetByRole(AriaRole.Link, new() { Name = "the notes" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(foyer.Address + "alpha/notes");
        await Expect(over).ToHaveCountAsync(0);
    }
}
