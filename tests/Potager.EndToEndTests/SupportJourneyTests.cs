using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

public partial class MapJourneyTests
{
    private static async Task<JsonNode[]> SupportsAsync(HttpClient api) => [.. ((await api.GetFromJsonAsync<JsonNode>("/potager/v1/supports", Ct))!["supports"]?.AsArray() ?? []).Select(s => s!)];

    [Fact]
    public async Task A_fence_is_drawn_with_a_finger_from_end_to_end()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        // For when it fails: whether what was pressed was sent, and answered.
        var output = TestContext.Current.TestOutputHelper;
        page.Request += (_, sent) => { if (sent.Method == "POST") output?.WriteLine($"{DateTime.Now:ss.fff} sent {new Uri(sent.Url).AbsolutePath}"); };
        page.Response += (_, answer) => { if (answer.Request.Method == "POST") output?.WriteLine($"{DateTime.Now:ss.fff} answered {answer.Status}"); };
        await phone.GoAsync("garden/edit");
        await page.GetByRole(AriaRole.Link, new() { Name = "Trellis or fence" }).TapAsync();
        await Expect(page.Locator("#where")).ToBeVisibleAsync();
        await Expect(page.Locator("#along")).ToBeHiddenAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Undo" })).ToBeHiddenAsync();
        await page.Locator("#kind").SelectOptionAsync(new SelectOptionValue { Label = "Fence" });
        await page.Locator(".map .ground").ScrollIntoViewIfNeededAsync();
        await phone.DragAsync(await phone.AtAsync(100, 550), await phone.AtAsync(700, 550));
        await Expect(page.Locator("#x1")).Not.ToHaveValueAsync("");
        await phone.PictureAsync("fence-drawn");
        // The bed's name is there once, styled as on any map.
        Assert.Equal(["middle"], await page.EvaluateAsync<string[]>("[...document.querySelectorAll('.map text')].filter(t => t.textContent === 'Box 1' && t.getBoundingClientRect().width > 0).map(t => getComputedStyle(t).textAnchor)"));
        Assert.Equal(0, await page.Locator(".map .frame use").CountAsync());
        double Metres(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var first = Metres(await page.Locator("#x1").InputValueAsync());
        Assert.InRange(first, 0.8, 1.2);
        Assert.InRange(Metres(await page.Locator("#x2").InputValueAsync()), 6.8, 7.2);
        // A finger on one end moves that end, and leaves the other.
        await phone.DragAsync(await phone.AtAsync(700, 550), await phone.AtAsync(500, 550));
        Assert.Equal(first, Metres(await page.Locator("#x1").InputValueAsync()));
        Assert.InRange(Metres(await page.Locator("#x2").InputValueAsync()), 4.8, 5.2);
        // Away from both ends, it moves the map and not the line. Undo goes back one drag at a time.
        var second = await page.Locator("#x2").InputValueAsync();
        await phone.DragAsync(await phone.AtAsync(300, 200), await phone.AtAsync(400, 300));
        Assert.Equal((first, second), (Metres(await page.Locator("#x1").InputValueAsync()), await page.Locator("#x2").InputValueAsync()));
        // What was typed since is a step of its own.
        await page.Locator("#y2").FillAsync("6.10");
        var undo = page.GetByRole(AriaRole.Button, new() { Name = "Undo" });
        await phone.PressAsync(undo);
        await Expect(page.Locator("#y2")).Not.ToHaveValueAsync("6.10");
        await Expect(page.Locator("#x2")).ToHaveValueAsync(second);
        await phone.PressAsync(undo);
        Assert.InRange(Metres(await page.Locator("#x2").InputValueAsync()), 6.8, 7.2);
        await phone.PressAsync(undo);
        await Expect(page.Locator("#x1")).ToHaveValueAsync("");
        await Expect(undo).ToBeHiddenAsync();
        // With nothing drawn, saving says so where it's seen, and Undo works on the page that comes back.
        await phone.PressAsync(page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }));
        await Expect(page.GetByText("There's no line yet.")).ToBeInViewportAsync();
        await Expect(undo).ToBeHiddenAsync();
        await phone.DragAsync(await phone.AtAsync(100, 550), await phone.AtAsync(700, 550));
        // There is one now, and nothing moved under the finger.
        await Expect(page.GetByText("There's no line yet.")).ToBeHiddenAsync();
        await phone.PressAsync(undo);
        await Expect(page.Locator("#x1")).ToHaveValueAsync("");
        // Undoing doesn't take the map out of sight: there's no scrolling back to draw again.
        await phone.DragAsync(await phone.AtAsync(100, 550), await phone.AtAsync(500, 550));
        await Expect(page.Locator("#x1")).Not.ToHaveValueAsync("");
        await phone.PressAsync(page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }));
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "To climb", Exact = true })).ToBeVisibleAsync();
        var fence = Assert.Single(await SupportsAsync(phone.Api));
        Assert.Equal(("SUPPORT_KIND_FENCE", 180), ((string)fence["kind"]!, (int)fence["heightCm"]!));
        Assert.InRange((int)fence["lengthCm"]!, 360, 440);
        Assert.Empty(phone.Problems);
    }

    /// <summary>Beans with nothing to climb are given a trellis, by plain forms too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Beans_are_given_something_to_climb(bool script)
    {
        await using var phone = await StartAsync(script);
        var (api, page) = (phone.Api, phone.Page);
        var bed = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]![0]!["id"]!;
        var plants = (await api.GetFromJsonAsync<JsonNode>("/potager/v1/plants", Ct))!["plants"]!.AsArray();
        string Plant(string name) => (string)plants.First(p => (string)p!["name"]! == name)!["id"]!;
        // Asked of beans, and of nothing that's known to climb or not to.
        await phone.GoAsync("plantings/new?bed=" + bed);
        var asked = page.GetByRole(AriaRole.Group, new() { Name = "Does it need something to climb?" });
        await page.Locator("#plant").SelectOptionAsync(Plant("Lettuce"));
        await Expect(asked).ToBeHiddenAsync();
        await page.Locator("#plant").SelectOptionAsync(Plant("Beans"));
        await api.PostAsJsonAsync("/potager/v1/supports", new { kind = "SUPPORT_KIND_STAKES", bedId = bed, along = "EDGE_MIDDLE", heightCm = 150 }, Ct);
        // Chosen for cucumbers, it's hidden for lettuce, and not sent.
        await phone.GoAsync($"plantings/new?bed={bed}&plant={Plant("Cucumbers")}");
        await Expect(page.Locator("#support")).Not.ToHaveValueAsync("");
        await page.Locator("#plant").SelectOptionAsync(Plant("Lettuce"));
        await Expect(page.Locator("#support")).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.Locator("h1")).Not.ToHaveTextAsync("Plant something");
        var lettuce = Assert.Single((await api.GetFromJsonAsync<JsonNode>("/potager/v1/plantings", Ct))!["plantings"]!.AsArray())!;
        Assert.Equal("", (string?)lettuce["supportId"] ?? "");
        (await api.DeleteAsync("/potager/v1/plantings/" + lettuce["id"], Ct)).EnsureSuccessStatusCode();
        (await api.DeleteAsync("/potager/v1/supports/" + (await SupportsAsync(api))[0]["id"], Ct)).EnsureSuccessStatusCode();
        await phone.GoAsync("plantings/new?bed=" + bed);
        await page.Locator("#plant").SelectOptionAsync(Plant("Beans"));
        await asked.GetByText("Yes", new() { Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        // Back to the garden, to plant the next thing, where it's said.
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/potager/garden$"));
        await Expect(page.Locator("a.li").Filter(new() { HasText = "Beans" })).ToContainTextAsync("Nothing to climb yet");
        var planting = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/plantings", Ct))!["plantings"]![0]!["id"]!;
        await phone.GoAsync("plantings/" + planting);
        await page.GetByRole(AriaRole.Link, new() { Name = "Add something to climb" }).ClickAsync();
        await Expect(page.Locator("#along")).ToBeVisibleAsync();
        await Expect(page.Locator("#x1")).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Climbs Trellis on the north edge of Box 1" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Add something to climb" })).ToHaveCountAsync(0);
        var trellis = (string)Assert.Single(await SupportsAsync(api))["id"]!;
        await phone.GoAsync("supports/" + trellis);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/potager/garden$"));
        Assert.Empty(await SupportsAsync(api));
        Assert.Empty(phone.Problems);
    }
}
