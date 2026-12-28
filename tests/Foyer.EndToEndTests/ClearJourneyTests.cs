using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>The bell, emptied by hand: on a phone, with JavaScript or without.</summary>
public class ClearJourneyTests(Services services, Browser browser)
{
    private static readonly AttentionItem Filter = new("Clean the filter behind the washing machine", "Dishwasher and laundry. Every 3 months. Last done 24 September", "/delta/filter", "See what is due", "2026-12-27");
    private static readonly AttentionItem Hoses = new("Check the hoses", "Due today", "/delta/hoses", "How", "2026-12-27");
    private static readonly AttentionItem Tap = new("Fix the tap", "It drips", "/delta/tap");

    [Theory]
    [InlineData(true, false, 390)]
    [InlineData(true, true, 360)]
    [InlineData(false, false, 390)]
    public async Task Clear_one_clear_all_and_put_back(bool script, bool split, int width)
    {
        var board = new Delta.Board { Waiting = [Filter, Hoses, Tap] };
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "delta"], () => [new Alpha(), new Delta(board)], null);
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = width, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("main .li")).ToHaveCountAsync(3);

        // The number is htmx's, so without JavaScript there's none.
        var bell = page.Locator(".tools a[href='/attention'] b");
        Task RingsAsync(int n) => !script || n == 0 ? Expect(bell).ToHaveCountAsync(0) : Expect(bell).ToContainTextAsync($"{n}");
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await RingsAsync(3);

        await page.Locator(".tools a[href='/attention']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Needs a look");
        await Expect(page.Locator("main")).ToContainTextAsync("Clearing takes it off your list. It doesn't mark it done.");
        var small = await page.EvaluateAsync<string[]>("""
            () => { const m = document.querySelector('main'), out = m.scrollWidth > m.clientWidth ? ['scrolls sideways'] : [];
              for (const e of m.querySelectorAll('button')) { const r = e.getBoundingClientRect(); if (r.height < 44 || r.width < 44 || r.right > innerWidth) out.push(`${e.textContent} is ${r.width}x${r.height}`); }
              for (const e of m.querySelectorAll('.li strong')) if (e.getBoundingClientRect().width < 180) out.push('no room for ' + e.textContent);
              return out; }
            """);
        Assert.Empty(small);
        // Long enough for the pages it leads to to have been fetched ahead, with the old list on them.
        if (script) await Task.Delay(3000, TestContext.Current.CancellationToken);

        await Button("Clear: " + Hoses.Title).ClickAsync();
        await Expect(page.Locator("main .li")).ToHaveCountAsync(2);
        await Expect(page.Locator("main")).Not.ToContainTextAsync(Hoses.Title);
        await RingsAsync(2);
        await page.GetByRole(AriaRole.Link, new() { Name = "Today" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync(Tap.Title);
        await Expect(page.Locator("main")).Not.ToContainTextAsync(Hoses.Title);
        await RingsAsync(2);
        await page.GoBackAsync();
        await Expect(page.Locator("main .li")).ToHaveCountAsync(2);
        await RingsAsync(2);

        // One that comes while the page is open isn't cleared with the rest.
        board.Waiting = [Filter, Hoses, Tap, new("Bins out", "Tonight", "/delta/bins")];
        await Button("Clear all").ClickAsync();
        await Expect(page.Locator("main .li")).ToHaveCountAsync(1);
        await Expect(page.Locator("main .li")).ToContainTextAsync("Bins out");
        await RingsAsync(1);
        await Button("Clear: Bins out").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Nothing needs a look.");
        await RingsAsync(0);

        await Button("Put back 4 cleared").ClickAsync();
        await Expect(page.Locator("main .li")).ToHaveCountAsync(4);
        await RingsAsync(4);
    }
}
