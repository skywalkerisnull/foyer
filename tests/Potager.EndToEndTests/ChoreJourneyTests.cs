using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>Lawns, hedges and the home's own chores.</summary>
public partial class MapJourneyTests
{
    private static string Soon(int days) => DateTime.UtcNow.AddHours(10).AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static async Task<string> IdAsync(HttpClient api, string path, object body) => (string)(await AddAsync(api, path, body))["id"]!;
    private static async Task<JsonNode[]> ListAsync(HttpClient api, string of) => [.. ((await api.GetFromJsonAsync<JsonNode>("/potager/v1/" + of, Ct))![of]?.AsArray() ?? []).Select(s => s!)];

    [Fact]
    public async Task A_lawn_is_drawn_from_corner_to_corner_under_the_beds()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Lawn", Exact = true }).TapAsync();
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Back lawn");
        await page.Locator(".map .ground").ScrollIntoViewIfNeededAsync();
        await phone.DragAsync(await phone.AtAsync(100, 400), await phone.AtAsync(700, 650));
        await Expect(page.Locator("#x1")).Not.ToHaveValueAsync("");
        await phone.PictureAsync("lawn-drawn");
        await phone.PressAsync(page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }));
        await Expect(page.Locator("h1")).ToHaveTextAsync("Back lawn");
        var at = Assert.Single(await ListAsync(phone.Api, "grounds"))["place"]!;
        Assert.InRange((int)at["x1Cm"]!, 70, 130);
        Assert.InRange((int)at["x2Cm"]!, 670, 730);
        Assert.InRange((int)at["y2Cm"]!, 620, 680);
        // The bed on it is still what's tapped.
        await phone.GoAsync("garden");
        await phone.PictureAsync("lawn-on-the-map");
        Assert.Equal("Box 1", await page.EvaluateAsync<string>("([x, y]) => (document.elementFromPoint(x, y).closest('a')?.getAttribute('aria-label') ?? document.elementFromPoint(x, y).closest('a')?.textContent ?? '').match(/Box 1/)?.[0] ?? ''", await MiddleAsync(phone, 300, 300)));
        Assert.Empty(phone.Problems);

        static async Task<double[]> MiddleAsync(Phone phone, double x, double y)
        {
            await phone.Page.Locator(".map .ground").ScrollIntoViewIfNeededAsync();
            var point = await phone.AtAsync(x, y);
            return [point.X, point.Y];
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hedge_is_named_and_trimmed_each_march(bool script)
    {
        await using var phone = await StartAsync(script: script);
        var page = phone.Page;
        ILocator Button(string name) => page.Locator("main").GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await phone.GoAsync("grounds/new?kind=hedge");
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Front hedge");
        await page.Locator("#where").SelectOptionAsync("");
        await Button("Save").TapAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Add a chore" }).TapAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Trim the hedge" }).TapAsync();
        // Where is known, and how often is theirs to say.
        await Expect(page.Locator("#about option:checked")).ToHaveTextAsync("Front hedge");
        await Expect(page.Locator("[name='Form.Count']")).ToHaveValueAsync("");
        if (script) await Expect(page.Locator("#spray")).ToBeHiddenAsync();
        await Button("Save").TapAsync();
        await Expect(page.Locator("#often-error")).Not.ToHaveTextAsync("");
        await page.Locator("[name='Form.Count']").FillAsync("6");
        await page.Locator("[name='Form.Unit']").SelectOptionAsync(new SelectOptionValue { Label = "months" });
        await page.Locator("#next").FillAsync(Soon(0));
        await page.Locator("#steps").FillAsync("Look for nests\nTrim the top");
        await Button("Save").TapAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Trim Front hedge");
        await Expect(page.Locator("main")).ToContainTextAsync("Every 6 months");
        await Expect(page.Locator("main ol li")).ToHaveCountAsync(2);

        // Somebody's coming, and then they aren't.
        await page.GetByText("Somebody's coming to do it").TapAsync();
        await page.Locator("#day").FillAsync(Soon(2));
        await page.Locator("#from").FillAsync("09:00");
        await page.Locator("#who").FillAsync("Green Edges");
        await Button("It's booked").TapAsync();
        await Expect(page.Locator("h2").First).ToHaveTextAsync("Booked");
        // Changing something else leaves the booking as it is.
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }).TapAsync();
        await Expect(page.Locator("#next")).ToHaveCountAsync(0);
        await page.Locator("#tools").FillAsync("Shears");
        await Button("Save").TapAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Shears");
        await Expect(page.Locator("h2").First).ToHaveTextAsync("Booked");
        await Expect(page.Locator(".facts")).ToContainTextAsync("9 am");
        // Nothing's for today, and what's next is there.
        await phone.GoAsync("jobs");
        await Expect(page.Locator("section:has(h2:text-is('Coming up'))").GetByRole(AriaRole.Link, new() { Name = "Trim Front hedge" })).ToContainTextAsync("Booked for");
        await page.GetByRole(AriaRole.Link, new() { Name = "Trim Front hedge" }).TapAsync();
        await Button("Cancel the booking").TapAsync();
        await Expect(page.Locator("h2").First).ToContainTextAsync("Due today");

        // It's in Jobs, and done from there.
        await phone.GoAsync("jobs");
        await phone.PictureAsync("chore-job");
        await page.GetByRole(AriaRole.Button, new() { Name = "Done: Trim Front hedge" }).TapAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Done: Trim Front hedge" })).ToHaveCountAsync(0);
        await phone.GoAsync("chores");
        await page.GetByRole(AriaRole.Link, new() { Name = "Trim Front hedge" }).TapAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Last trimmed today");
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo: " }).TapAsync();
        await Expect(page.Locator("h2").First).ToContainTextAsync("Due today");
        await Button("Skip this time").TapAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("skipped");
        Assert.Empty(phone.Problems);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lawn_is_sprayed_from_its_chore_and_everyone_is_told_to_keep_off(bool script)
    {
        await using var phone = await StartAsync(script: script);
        var page = phone.Page;
        var lawn = await IdAsync(phone.Api, "grounds", new { kind = "GROUND_KIND_LAWN", name = "Back lawn" });
        var product = await IdAsync(phone.Api, "spray-products", new { name = "Shed weeder", keepOffHours = 30 });
        await IdAsync(phone.Api, "chores", new { kind = "CHORE_KIND_SPRAY", about = new { groundId = lawn }, when = new { repeat = new { every = new { count = 8, unit = "EVERY_UNIT_WEEKS" } } }, nextDue = Soon(0), sprayProductId = product });
        await phone.GoAsync("jobs");
        await page.GetByRole(AriaRole.Link, new() { Name = "Look: Spray Back lawn" }).TapAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "I've sprayed", Exact = true }).TapAsync();
        await Expect(page.GetByLabel("Back lawn")).ToBeCheckedAsync();
        // Nothing's picked from a lawn.
        if (script) await Expect(page.Locator("[name='Form.Days']")).ToBeHiddenAsync();
        await page.Locator("main form button.p").Last.TapAsync();
        await page.WaitForURLAsync(u => !u.Contains("/spray/new", StringComparison.Ordinal));
        await phone.GoAsync("jobs");
        await Expect(page.Locator("main")).ToContainTextAsync("Keep children and pets off Back lawn until");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Look: Spray Back lawn" })).ToHaveCountAsync(0);
        // On Home it's said once.
        await page.GotoAsync(phone.Foyer.Address.ToString());
        await Expect(page.Locator("h2", new() { HasText = "In the garden" })).ToBeVisibleAsync();
        await Expect(page.GetByText("Keep children and pets off Back lawn until")).ToHaveCountAsync(1);
        Assert.Empty(phone.Problems);
    }

    /// <summary>Every new page at each width, light and dark.</summary>
    [Fact]
    public async Task The_chores_pages_fit()
    {
        await using var phone = await StartAsync(house: true);
        var (api, shots) = (phone.Api, Environment.GetEnvironmentVariable("SHOTS"));
        var lawn = await IdAsync(api, "grounds", new { kind = "GROUND_KIND_LAWN", name = "Back lawn", place = new { x1Cm = 50, y1Cm = 350, x2Cm = 850, y2Cm = 680 } });
        await IdAsync(api, "grounds", new { kind = "GROUND_KIND_LAWN", name = "Round lawn", place = new { x1Cm = 550, y1Cm = 60, x2Cm = 850, y2Cm = 300, round = true } });
        var hedge = await IdAsync(api, "grounds", new { kind = "GROUND_KIND_HEDGE", name = "Front hedge", place = new { x1Cm = 20, y1Cm = 20, x2Cm = 500, y2Cm = 20 } });
        object Every(int n) => new { repeat = new { every = new { count = n, unit = "EVERY_UNIT_WEEKS" }, months = new[] { 9, 10, 11, 12, 1, 2, 3, 4 }, otherwise = new { count = 1, unit = "EVERY_UNIT_MONTHS" } } };
        var mow = await IdAsync(api, "chores", new { kind = "CHORE_KIND_MOW", about = new { groundId = lawn }, when = Every(2), nextDue = Soon(0), daysWanted = new[] { "DAY_WANTED_DRY" }, steps = new[] { "Pick up the toys", "Mow" }, tools = "Mower, rake", makesWaste = true });
        var trim = await IdAsync(api, "chores", new { kind = "CHORE_KIND_TRIM", about = new { groundId = hedge }, when = Every(20), nextDue = Soon(2), makesWaste = true });
        await IdAsync(api, "chores", new { kind = "CHORE_KIND_WEED", when = new { whenWanted = true } });
        var spray = await IdAsync(api, "chores", new { kind = "CHORE_KIND_SPRAY", about = new { groundId = lawn }, when = Every(8) });
        (await api.PostAsJsonAsync($"/potager/v1/chores/{mow}:finish", new { doneOn = Soon(-20) }, Ct)).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync($"/potager/v1/chores/{mow}:book", new { booking = new { on = Soon(1), from = "09:00", to = "11:00", who = "Green Edges", phone = "0400 000 000", note = "Unlock the side gate" } }, Ct)).EnsureSuccessStatusCode();
        var product = await IdAsync(api, "spray-products", new { name = "Shed weeder", keepOffHours = 30 });
        (await api.PostAsJsonAsync("/potager/v1/sprays", new { spray = new { productId = product, groundIds = new[] { lawn } } }, Ct)).EnsureSuccessStatusCode();
        var day = "BIN_WEEKDAY_" + DateTime.UtcNow.AddHours(10).AddDays(4).DayOfWeek.ToString().ToUpperInvariant();
        (await api.PostAsJsonAsync("/tablinum/v1/bins", new { name = "Green", lid = "#27b981", count = 1, holds = "", gardenWaste = true, schedule = new { every = new { weeks = 2, known = Soon(4), day } } }, Ct)).EnsureSuccessStatusCode();
        string[] paths = ["potager/garden", "potager/garden/edit", "potager/grounds/" + lawn, "potager/grounds/new?kind=hedge", "potager/chores", "potager/chores/new", "potager/chores/new?kind=fertilise", $"potager/chores/{mow}", $"potager/chores/{mow}/edit", $"potager/chores/{spray}", "potager/jobs", "potager/spray/new?ground=" + lawn, "potager/spray/products/" + product, "", $"potager/chores/{trim}", "around", "calendar"];
        // When the green bin goes comes from Tablinum after the page, and only takes its own place on it.
        await phone.GoAsync("chores/" + trim);
        await Expect(phone.Page.Locator("main .bins-line")).ToContainTextAsync("next goes on");
        await Expect(phone.Page.Locator("h1")).ToHaveTextAsync("Trim Front hedge");
        var state = await phone.Page.Context.StorageStateAsync();
        foreach (var (width, scheme) in new[] { (320, ColorScheme.Light), (390, ColorScheme.Light), (390, ColorScheme.Dark), (820, ColorScheme.Light), (820, ColorScheme.Dark), (1440, ColorScheme.Light), (1440, ColorScheme.Dark) })
        {
            await using var context = await browser.Chromium.NewContextAsync(new() { StorageState = state, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 2600 } });
            var page = await context.NewPageAsync();
            foreach (var (n, path) in paths.Index())
            {
                await page.GotoAsync(new Uri(phone.Foyer.Address, "/" + path).ToString());
                await Expect(page.Locator("h1").First).ToBeVisibleAsync();
                if (path.EndsWith(trim, StringComparison.Ordinal)) await Expect(page.Locator("main .bins-line")).ToBeVisibleAsync();
                await page.EvaluateAsync("document.querySelectorAll('main details').forEach(d => d.open = true)");
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"/{path} runs off the side at {width}");
                if (shots is not null && width != 320) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"chores-{n:00}-{width}-{scheme}.png"), FullPage = true });
            }
        }
    }
}
