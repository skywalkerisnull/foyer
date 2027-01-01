using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>"Shop today": from the week's list to the next few days', ticking, starting again and undoing, and ticking with no connection.</summary>
[Collection(E2eCollection.Name)]
public class ShopTodayJourneyTests(E2eFixture fixture)
{
    private async Task<string> PlanTomorrowAsync(IPage page, int slot = 3)
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", $"Noodles {tag}");
        await page.FillAsync("#servings", "4");
        await page.FillAsync("#ingredients", $"40 g noodles{tag}\n1 tsp salt {tag}\n1 tsp pepper {tag}");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync($"Noodles {tag}");
        var tomorrow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).AddDays(1);
        await PlanUi.PlanAsync(page, fixture.BaseUrl, tomorrow.ToString("yyyy-MM-dd"), "recipe", $"Noodles {tag}", slot);
        return $"noodles{tag}";
    }

    [Fact]
    public async Task On_a_phone_we_shop_today_start_again_and_undo()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        var noodles = await PlanTomorrowAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/shopping");
        await page.GetByRole(AriaRole.Link, new() { Name = "Shop today" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Shop today");

        // The list comes before what it's for, which is folded.
        await Expect(page.Locator("#shopping-for")).Not.ToHaveAttributeAsync("open", "");
        Assert.True((await page.Locator("#shopping-to-buy").BoundingBoxAsync())!.Y < (await page.Locator("#shopping-for").BoundingBoxAsync())!.Y);

        // The days are changed without typing anything. A fortnight, as fewer days may be the week's own.
        await page.Locator("#shop-days > summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "14 days" }).ClickAsync();
        await Expect(page.Locator("#shop-days a[aria-current]")).ToHaveTextAsync("14 days");
        var row = page.Locator(".shopping-item", new() { HasText = noodles });
        await row.GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(row).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("checked"));

        await page.Locator("#start-again > summary").ClickAsync();
        Assert.True(await page.EvaluateAsync<bool>("Math.max(document.documentElement.scrollWidth, document.querySelector('main').scrollWidth) <= 390"));
        await PlanUi.ShotAsync(page, "shop-today-start-again");
        await page.GetByRole(AriaRole.Button, new() { Name = "Start a fresh shop" }).ClickAsync();
        await Expect(page.Locator(".shopping-got")).ToContainTextAsync("got today");
        await Expect(row).ToHaveCountAsync(0);
        // Pressed at the bottom of the list, the way back is at its top, and in view.
        await Expect(page.Locator(".shopping-started button")).ToBeInViewportAsync();
        await PlanUi.ShotAsync(page, "shop-today-fresh");
        await page.Locator(".shopping-started").GetByRole(AriaRole.Button).ClickAsync();
        await Expect(row).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("checked"));
    }

    [Fact]
    public async Task A_tick_made_with_no_connection_is_sent_when_its_back()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        var noodles = await PlanTomorrowAsync(page, slot: 2);
        await page.GotoAsync(fixture.BaseUrl + "/mise/shopping/today");
        var row = page.Locator(".shopping-item", new() { HasText = noodles });
        await Expect(row).ToHaveCountAsync(1);

        await page.Context.SetOfflineAsync(true);
        await row.GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(row).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("checked"));
        // Everything answered folds to one line, here too.
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Have (them all|the rest)") }).ClickAsync();
        await Expect(page.Locator("details#shopping-check > summary")).ToContainTextAsync("All checked");
        await page.Context.SetOfflineAsync(false);

        // The page sends them and draws itself again when it likes, so it's Mise that's asked.
        using var api = await fixture.ApiClientAsync("parent");
        var (ticked, tries) = (0, 0);
        while (ticked < 2 && tries++ < 60)
        {
            await Task.Delay(250, TestContext.Current.CancellationToken);
            var list = System.Text.Json.Nodes.JsonNode.Parse(await api.GetStringAsync("mise/v1/shopping-days", TestContext.Current.CancellationToken))!;
            ticked = list["items"]!.AsArray().Count(i => ((string)i!["name"]!) is var name && (name == noodles || name == noodles.Replace("noodles", "salt ")) && i["checked"]?.GetValue<bool>() == true);
        }

        Assert.Equal(2, ticked);
    }
}
