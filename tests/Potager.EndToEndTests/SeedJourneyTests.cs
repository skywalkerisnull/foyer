using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

public class SeedJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory, InlineData(true), InlineData(false)]
    public async Task Eight_packets_from_one_screen_on_a_phone(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        using var api = await foyer.ApiAsync("parent");
        (await api.PostAsJsonAsync("/potager/v1/beds", new { name = "Back fence" }, Ct)).EnsureSuccessStatusCode();
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await page.GotoAsync(new Uri(foyer.Address, "/potager/seeds").ToString());
        await page.GetByRole(AriaRole.Link, new() { Name = "Add packets" }).ClickAsync();

        await page.GetByLabel("Kept in").FillAsync("Shed tin");
        string[] plants = ["Beans", "Basil", "Beetroot", "Carrots", "Radishes", "Silverbeet", "Purple okra", "Tomatoes"];
        ILocator Line(int n) => page.GetByRole(AriaRole.Group, new() { Name = $"Packet {n}", Exact = true });
        for (var n = 1; n <= plants.Length; n++)
        {
            await Line(n).GetByLabel("Plant").FillAsync(plants[n - 1]);
            await Line(n).GetByLabel("Variety").FillAsync("Kind " + n);
        }

        await Line(2).GetByLabel("Nearly out").CheckAsync();
        // More lines keeps what's typed, and a line that's wrong says so in its own place.
        await page.GetByRole(AriaRole.Button, new() { Name = "More lines" }).ClickAsync();
        await Expect(Line(16)).ToBeVisibleAsync();
        await Expect(Line(8).GetByLabel("Plant")).ToHaveValueAsync("Tomatoes");
        await Line(10).GetByLabel("Variety").FillAsync("Of what?");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save these" }).ClickAsync();
        await Expect(Line(10)).ToContainTextAsync("Say what it is.");
        await Line(10).GetByLabel("Variety").FillAsync("");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save these" }).ClickAsync();

        await Expect(page.Locator("h1")).ToHaveTextAsync("Seeds");
        await Expect(page.Locator("main a.li[href^='/potager/seeds/']")).ToHaveCountAsync(8);
        await page.GetByRole(AriaRole.Link, new() { Name = "Basil ‘Kind 2’" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Nearly out · Shed tin");
        await page.GetByRole(AriaRole.Link, new() { Name = "Plant these" }).ClickAsync();
        await Expect(page.Locator("#plant option:checked")).ToHaveTextAsync("Basil ‘Kind 2’");
        await page.GetByLabel("Where").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        // Only asked of what's from a packet.
        var left = page.GetByLabel("Left in the packet afterwards");
        var basil = await page.Locator("#plant").InputValueAsync();
        await page.Locator("#plant").SelectOptionAsync(new SelectOptionValue { Label = "Mint" });
        await Expect(left).ToBeHiddenAsync();
        await page.Locator("#plant").SelectOptionAsync(basil);
        await left.SelectOptionAsync("None");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Garden");
        await page.GotoAsync(new Uri(foyer.Address, "/potager/seeds").ToString());
        await Expect(page.Locator("details summary", new() { HasText = "Used up (1)" })).ToBeVisibleAsync();

        var planted = Assert.Single((await api.GetFromJsonAsync<JsonNode>("/potager/v1/plantings", Ct))!["plantings"]!.AsArray())!;
        Assert.Equal(("Basil", "Kind 2"), ((string)planted["plantName"]!, (string)planted["variety"]!));
    }
}
