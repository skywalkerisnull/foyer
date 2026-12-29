using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>Following pay through a holding account to a loan, by the accounts' own figures and by the picture, which a phone has too.</summary>
public sealed class FlowJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Money_is_followed_from_the_pay_to_the_loan(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var holding = await scene.AddAccountAsync("Loan holding", AccountKind.Savings, 5_000);
        await scene.TransferAsync(scene.Everyday, holding, new(2026, 12, 19), 210_000);
        await scene.TransferAsync(holding, scene.Loan, new(2026, 12, 21), 200_000);
        var page = await scene.SignInAsync(javaScript, phone);

        await page.Locator("nav.tabs a", new() { HasText = "Activity" }).ClickAsync();
        await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = "Money flow" }).Locator("visible=true").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "21 Nov to 25 Dec" })).ToBeVisibleAsync();
        var picture = page.Locator(".flow-picture > svg");
        // The whole way, an account a line.
        await Assertions.Expect(page.Locator(".flow-line")).ToHaveCountAsync(3);
        // One of the two drawings.
        await Assertions.Expect(page.Locator(".flow-narrow > svg")).ToBeVisibleAsync(new() { Visible = phone });
        if (phone) await Assertions.Expect(picture).ToBeHiddenAsync();
        else
        {
            await Assertions.Expect(picture).ToBeVisibleAsync();
            await Assertions.Expect(picture.Locator("a", new() { HasText = "Everyday to Loan holding: $2,100.00, 1 transfer, 19 Dec" })).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex($"account_id={scene.Everyday.Id}"));
        }

        // From account to account, down the page. Each opens as it is reached.
        await Card(scene.Everyday).Locator("summary").ClickAsync();
        await Card(scene.Everyday).GetByRole(AriaRole.Link, new() { Name = "to Loan holding" }).ClickAsync();
        await page.WaitForURLAsync($"**/flow#flow-{holding.Id}-sums");
        await Assertions.Expect(Card(holding)).ToBeInViewportAsync();
        await Assertions.Expect(Card(holding).Locator(".flow-ended td")).ToContainTextAsync("$150.00");
        await Card(holding).GetByRole(AriaRole.Link, new() { Name = "to Home loan" }).ClickAsync();
        await Assertions.Expect(Card(scene.Loan).Locator(".flow-ended")).ToBeVisibleAsync();

        // The same money from one pay to the next.
        var period = page.Locator("details.flow-by", new() { HasText = "Period:" });
        await Assertions.Expect(period.Locator("summary")).ToHaveTextAsync("Period: 5 weeks");
        await period.Locator("summary").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Employer Pay", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "11 Dec 2026 to today" })).ToBeVisibleAsync();
        await Assertions.Expect(period.Locator("summary")).ToHaveTextAsync("Period: from one pay to the next");
        await page.GetByRole(AriaRole.Link, new() { Name = "Pay before" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "27 Nov 2026 to 10 Dec 2026" })).ToBeVisibleAsync();

        // One account, followed on. The period is kept.
        await page.GetByRole(AriaRole.Link, new() { Name = "Latest pay" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "11 Dec 2026 to today" })).ToBeVisibleAsync();
        await page.Locator(".flow-by summary", new() { HasText = "Account:" }).ClickAsync();
        await page.Locator(".flow-by").GetByRole(AriaRole.Link, new() { Name = holding.Name, Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = $"{holding.Name}, 11 Dec 2026 to today" })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".flow-line")).ToHaveCountAsync(2);
        await Assertions.Expect(Card(holding).GetByRole(AriaRole.Link, new() { Name = "to Home loan" })).ToBeVisibleAsync();

        ILocator Card(Account account) => page.Locator("#flow-" + account.Id);
    }

    /// <summary>The menu, a step back and on, and the page opened afresh.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_period_chosen_on_a_phone_is_what_the_page_opens_on_next_time(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var page = await scene.SignInAsync(javaScript, phone: true);
        var period = page.Locator("details.flow-by", new() { HasText = "Period:" });
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow");
        await Assertions.Expect(Heading("21 Nov to 25 Dec")).ToContainTextAsync("Last 5 weeks");

        await page.GetByRole(AriaRole.Link, new() { Name = "The 5 weeks before" }).ClickAsync();
        await Assertions.Expect(Heading("17 Oct to 20 Nov")).ToBeVisibleAsync();
        await page.GoBackAsync();
        await Assertions.Expect(Heading("21 Nov to 25 Dec")).ToBeVisibleAsync();

        await period.Locator("summary").ClickAsync();
        Assert.Equal(["5 weeks", "A month to today", "28 days", "Employer Pay", "Calendar month"], await period.GetByRole(AriaRole.Button).AllInnerTextsAsync());
        foreach (var button in await period.GetByRole(AriaRole.Button).AllAsync()) Assert.True((await button.BoundingBoxAsync())!.Height >= 44);
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
        await period.GetByRole(AriaRole.Button, new() { Name = "A month to today" }).ClickAsync();
        await Assertions.Expect(Heading("26 Nov to 25 Dec")).ToBeVisibleAsync();
        await page.WaitForURLAsync("**/flow?period=to-date&date=2026-12-25");

        // An address somebody opened changes nothing.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow?period=28-days");
        await Assertions.Expect(Heading("28 Nov to 25 Dec")).ToBeVisibleAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow");
        await Assertions.Expect(Heading("26 Nov to 25 Dec")).ToBeVisibleAsync();
        await Assertions.Expect(period.Locator("summary")).ToHaveTextAsync("Period: a month to today");

        ILocator Heading(string dates) => page.GetByRole(AriaRole.Heading, new() { Name = dates });
    }

    /// <summary>What came back is drawn once it is asked for, and the next time too.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Both_ways_shows_what_came_back_and_is_kept(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var savings = await scene.AddAccountAsync("My savings", AccountKind.Savings, 5_000);
        await scene.TransferAsync(scene.Everyday, savings, new(2026, 12, 14), 50_000);
        await scene.TransferAsync(savings, scene.Everyday, new(2026, 12, 21), 20_000);
        var page = await scene.SignInAsync(javaScript, phone);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow?period=28-days");
        var picture = page.Locator(phone ? ".flow-narrow > svg" : ".flow-picture > svg");
        await Assertions.Expect(picture).ToBeVisibleAsync();
        await Assertions.Expect(picture.Locator(".flow-back")).ToHaveCountAsync(0);
        await Assertions.Expect(Way("Net")).ToHaveAttributeAsync("aria-current", "true");

        // The words under the picture change it as the switch does.
        await page.GetByText("The picture leaves out the $200.00 that went round.").GetByRole(AriaRole.Button, new() { Name = "Both ways" }).ClickAsync();
        await Assertions.Expect(Way("Both ways")).ToHaveAttributeAsync("aria-current", "true");
        // Of the two drawings only the wide one has links.
        await Assertions.Expect(picture.Locator(phone ? "g[data-name]" : "a", new() { HasText = "My savings to Everyday: $200.00 back, 1 transfer, 21 Dec" })).ToHaveCountAsync(1);
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "28 Nov to 25 Dec" })).ToBeVisibleAsync();
        // As high as the choices beside it: a finger's width on a phone, and a control's with a mouse.
        var height = (await Way("Net").BoundingBoxAsync())!.Height;
        Assert.Equal((await page.Locator(".switch a", new() { HasText = "What happened" }).BoundingBoxAsync())!.Height, height, 1.0);
        if (phone) Assert.True(height >= 44, $"It is {height} high.");
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
        if (phone) Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooSmall));
        // Nothing lies over the way to an earlier period.
        await page.GetByRole(AriaRole.Link, new() { Name = "The 28 days before" }).ClickAsync(new() { Trial = true });

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow");
        await Assertions.Expect(picture.Locator(".flow-back").First).ToBeVisibleAsync();
        await Way("Net").ClickAsync();
        await Assertions.Expect(Way("Net")).ToHaveAttributeAsync("aria-current", "true");
        await Assertions.Expect(picture.Locator(".flow-back")).ToHaveCountAsync(0);

        ILocator Way(string name) => page.Locator("form.switch").GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    /// <summary>The switcher keeps the address of the page it left, and a period that ends today isn't over a week later.</summary>
    [Fact]
    public async Task Coming_back_from_another_part_a_week_on_shows_the_period_that_ends_then()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow");
        foreach (var (choice, then, later) in new[] { ("28 days", "28 Nov to 25 Dec", "5 Dec 2026 to 1 Jan 2027"), ("Employer Pay", "11 Dec 2026 to today", "11 Dec 2026 to today") })
        {
            scene.Host.GoOnTo(Scene.Today);
            await page.Locator("details.flow-by summary", new() { HasText = "Period:" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = choice, Exact = true }).ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = then })).ToBeVisibleAsync();

            await page.Locator("#switcher summary").ClickAsync();
            await page.Locator("#switcher nav a:not([data-to=prospera])").First.ClickAsync();
            await Assertions.Expect(page.Locator("#app")).Not.ToHaveAttributeAsync("data-area", "prospera");
            scene.Host.GoOnTo(Scene.Today.AddDays(7));
            await page.Locator("#switcher summary").ClickAsync();
            await page.Locator("#switcher nav a[data-to=prospera]").ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = later })).ToBeVisibleAsync();
        }

        // One that is over is come back to as it was.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow?period=28-days&date=2026-12-04");
        await Assertions.Expect(page.Locator("#switcher nav a[data-to=prospera]")).ToHaveAttributeAsync("href", "/prospera/flow?period=28-days&date=2026-12-04");
    }

    /// <summary>All the accounts, one of them, and what was planned.</summary>
    [Fact]
    public async Task On_a_phone_the_picture_is_seen_whole_and_answers_a_touch()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var holding = await scene.AddAccountAsync("Loan holding", AccountKind.Savings, 5_000);
        await scene.TransferAsync(scene.Everyday, holding, new(2026, 12, 19), 210_000);
        await scene.TransferAsync(holding, scene.Loan, new(2026, 12, 21), 200_000);
        // The pay is due from January on, and this in the month that is shown.
        await scene.Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Saving", Kind = RecurringKind.Transfer, AccountId = scene.Everyday.Id, OtherAccountId = holding.Id, AmountCents = -50_000, Frequency = Frequency.Monthly, FirstDue = new() { Year = 2026, Month = 12, Day = 28 }, MatchText = "SAVING",
        });
        var page = await scene.SignInAsync(phone: true, touch: true);
        var (picture, tip) = (page.Locator(".flow-narrow > svg"), page.Locator(".chart-tip"));

        foreach (var query in new[] { "", "?account=" + holding.Id, "?view=planned" })
        {
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow" + query);
            await Assertions.Expect(picture).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator(".flow-picture > svg")).ToBeHiddenAsync();
            var box = (await picture.BoundingBoxAsync())!;
            Assert.True(box is { X: >= 0, Width: > 300, Height: > 100 } && box.X + box.Width <= 390, $"{query}: {box.X} and {box.Width} wide, {box.Height} high");
            Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
            Assert.True(await picture.EvaluateAsync<double>("e => Math.min(...[...e.querySelectorAll('text')].map(t => parseFloat(getComputedStyle(t).fontSize))) * e.getBoundingClientRect().width / e.viewBox.baseVal.width") >= 12, "Its words are too small to read.");
        }

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/flow");
        await picture.Locator("[data-name='Loan holding']").TapAsync();
        await Assertions.Expect(tip.Locator(".chart-tip-date")).ToHaveTextAsync("Loan holding");
        await Assertions.Expect(tip.Locator(".chart-tip-said")).ToContainTextAsync("Out $2,000.00");
        var at = (await tip.BoundingBoxAsync())!;
        Assert.True(at.X >= 0 && at.X + at.Width <= 390 && at.Y >= 0, "The figures are off the screen.");

        // A band, wherever it is on top.
        var place = await picture.EvaluateAsync<float[]>("""
            svg => {
                const band = svg.querySelector('[data-name="Loan holding to Home loan"]');
                band.scrollIntoView({ block: 'center', behavior: 'instant' });
                const box = band.getBoundingClientRect();
                for (let y = box.top + box.height / 2; y < box.bottom; y += 2)
                    for (let x = box.left; x <= box.right; x += 2)
                        if (document.elementFromPoint(x, y)?.closest('[data-flow]') === band) return [x, y];
                return [];
            }
            """);
        await page.Touchscreen.TapAsync(place[0], place[1]);
        await Assertions.Expect(tip.Locator(".chart-tip-date")).ToHaveTextAsync("Loan holding to Home loan");
        await Assertions.Expect(tip.Locator(".chart-tip-said")).ToHaveTextAsync("$2,000.00, 1 transfer, 21 Dec");
        await Assertions.Expect(picture.Locator("[data-name].is-at")).ToHaveCountAsync(1);

        // Anywhere else puts it away.
        await page.Locator("h1").TapAsync();
        await Assertions.Expect(tip).ToBeHiddenAsync();
        await Assertions.Expect(picture.Locator(".is-at")).ToHaveCountAsync(0);
    }
}
