using Feeding.Module.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class LumenJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private const string Long = "## In short\n\nSleep is **steady**.\n\n| Day | Night | Naps | Longest | Woke |\n|---|---|---|---|---|\n| Mon | 9h | 3h | 5h | 06:10 |\n| Tue | 10h | 2h 30m | 6h | 06:40 |\n\n- One\n- Two\n\n";

    [Theory, MemberData(nameof(Ways))]
    public async Task A_question_answered_as_it_comes_and_a_draft_confirmed(bool script, int width, bool dark)
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(Containers, null, model.Settings);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync($"{app.Address}feeding/lumen/new?label=Today&range=Today&text=Summarise%20today%20so%20far.");
        var box = page.GetByLabel("Your question");
        await Expect(box).ToHaveValueAsync("Summarise today so far.");
        await visit.LooksRightAsync(Named("lumen-new", script, width));
        await box.FillAsync("How has sleep been?");
        await page.GetByRole(AriaRole.Button, new() { Name = "See what's sent first" }).ClickAsync();
        await Expect(page.Locator("#preview")).ToContainTextAsync("today so far");
        await Expect(box).ToHaveValueAsync("How has sleep been?");

        var go = new TaskCompletionSource();
        model.Uses("get_sleep", new { }).Says("Looked at the sleeps.").Waits(Long, go.Task, string.Concat(Enumerable.Repeat("Another paragraph about sleep, long enough to run on.\n\n", 30)));
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "How has sleep been?", Level = 1 })).ToBeVisibleAsync();
        if (!script)
        {
            await page.WaitForTimeoutAsync(500);
            await page.GetByRole(AriaRole.Link, new() { Name = "See if it's finished" }).ClickAsync();
        }

        await Expect(page.Locator("#reply")).ToContainTextAsync("steady");
        await visit.LooksRightAsync(Named("lumen-answering", script, width));
        // What's being typed meanwhile isn't touched.
        await page.GetByLabel("Ask something else").FillAsync("And feeds");
        go.SetResult();
        if (!script)
        {
            await page.WaitForTimeoutAsync(500);
            await page.GetByRole(AriaRole.Link, new() { Name = "See if it's finished" }).ClickAsync();
        }

        await Expect(page.Locator("#reply")).Not.ToHaveAttributeAsync("aria-busy", "true");
        await Expect(page.Locator("#reply")).ToContainTextAsync("How it got there");
        if (script) await Expect(page.GetByLabel("Ask something else")).ToHaveValueAsync("And feeds");
        await visit.LooksRightAsync(Named("lumen-answered", script, width));

        model.Uses("propose_event", new { events = new[] { new { category = "Milestone", title = "First laugh", notes = "At the dog" }, new { category = "Milestone", title = "First laugh", notes = "" } } });
        await page.GetByLabel("Ask something else").FillAsync("Log the first laugh");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        if (!script)
        {
            await page.WaitForTimeoutAsync(1000);
            await page.ReloadAsync();
        }

        var draft = page.Locator(".draft");
        await Expect(draft.GetByRole(AriaRole.Checkbox)).ToHaveCountAsync(2);
        await Expect(draft.GetByRole(AriaRole.Checkbox).First).ToBeCheckedAsync();
        await Expect(draft.GetByRole(AriaRole.Checkbox).Last).Not.ToBeCheckedAsync();
        // The last question is on the screen, not lost below a long answer.
        if (script) await Expect(page.Locator(".asked").Last).ToBeInViewportAsync();
        await visit.LooksRightAsync(Named("lumen-draft", script, width));
        await draft.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
        await Expect(draft).ToContainTextAsync("Logged 1 event.");
        await page.GetByRole(AriaRole.Link, new() { Name = "All conversations" }).ClickAsync();
        await Expect(page.Locator("#live-lumen")).ToContainTextAsync("4 messages");
        await visit.LooksRightAsync(Named("lumen-log", script, width));
    }

    [Fact]
    public async Task Someone_who_scrolled_up_is_left_there_as_the_answer_comes()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(Containers, null, [.. model.Settings, "--Lumen:LiteLlm:DefaultModel=plain"]);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync($"{app.Address}feeding/lumen/new?text=First");
        model.Says(string.Concat(Enumerable.Repeat("An early paragraph.\n\n", 40)));
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        // Answered out of any request, which on a busy machine takes a while.
        await Expect(page.Locator("#reply")).ToContainTextAsync("early", new() { Timeout = 20_000 });
        var go = new TaskCompletionSource();
        model.Waits("Begun. ", go.Task, string.Concat(Enumerable.Repeat("A later paragraph.\n\n", 40)));
        await page.GetByLabel("Ask something else").FillAsync("Second");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
        await Expect(page.Locator("#reply")).ToContainTextAsync("Begun");
        // It goes to the newest a moment after that's there.
        await page.WaitForFunctionAsync("() => document.getElementById('main').scrollTop > 500");
        await page.EvaluateAsync("document.getElementById('main').scrollTop = 40");
        go.SetResult();
        await Expect(page.Locator("#reply")).ToContainTextAsync("later");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(40, await page.EvaluateAsync<int>("Math.round(document.getElementById('main').scrollTop)"));
    }
}

/// <summary>Foyer's ADR-0022: Lumen turned on from the page it's asked from, and what goes shown first.</summary>
public class LumenPanelJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task The_timeline_is_summarised(bool script, int width, bool dark)
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(Containers, null, model.ForFoyer);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/timeline?days=30");
        var summarise = page.GetByRole(AriaRole.Link, new() { Name = "Summarise the last 30 days" });
        await summarise.ClickAsync();
        // Off, it's asked about there, once, and by name.
        var lumen = page.Locator(".lumen");
        await Expect(lumen.GetByRole(AriaRole.Heading, new() { Name = "records to Nobody Pty Ltd?" })).ToBeVisibleAsync();
        await Expect(lumen.GetByText("About Lumen")).ToHaveCountAsync(0);
        await visit.LooksRightAsync(Named("lumen-off", script, width));
        await lumen.GetByRole(AriaRole.Button, new() { Name = "Turn it on" }).ClickAsync();

        await Expect(lumen).ToContainTextAsync("Ready when you are.");
        await Expect(lumen).ToContainTextAsync("From Timeline");
        await Expect(lumen).ToContainTextAsync("Based on last 30 days");
        await Expect(lumen.Locator("textarea[name=text]")).ToHaveValueAsync("Summarise the last 30 days.");
        await Expect(lumen).ToContainTextAsync("not medical advice");
        // Where it's written stays in view, however much goes with it, and what closes it is level with its name.
        await Expect(lumen.Locator("textarea[name=text]")).ToBeInViewportAsync();
        if (script) Assert.True(await page.EvaluateAsync<bool>("""
            (() => { const mid = e => { const r = e.getBoundingClientRect(); return r.top + r.height / 2; };
                const [close, list, title] = ['#lumen-over>button', '#lumen-over .top .ib', '#lumen-title'].map(q => mid(document.querySelector(q)));
                return Math.abs(close - list) < 2 && Math.abs(close - title) < 3; })()
            """));
        await visit.LooksRightAsync(Named("lumen-ready", script, width));
        Assert.Empty(model.Asked);

        model.Says("A steady month.");
        await lumen.GetByRole(AriaRole.Button, new() { Name = "Send", Exact = true }).ClickAsync();
        await Expect(lumen.Locator(".asked")).ToContainTextAsync("Summarise the last 30 days.");
        if (!script)
        {
            await page.WaitForTimeoutAsync(1500);
            await page.ReloadAsync();
            await Expect(lumen).ToContainTextAsync("A steady month.");
            return;
        }

        await Expect(lumen).ToContainTextAsync("A steady month.");
        await visit.LooksRightAsync(Named("lumen-panel", script, width));
        await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();
        await Expect(page.Locator("#lumen-over[open]")).ToHaveCountAsync(0);
        await Expect(summarise).ToBeFocusedAsync();
        Assert.EndsWith("/feeding/timeline?days=30", page.Url);
    }
}
