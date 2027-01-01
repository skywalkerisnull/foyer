using Feeding.Module.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>The camera, the weather station and the AI gateway given on Running Foyer's pages, and the camera read from the server's files and copied across.</summary>
public class ServicesJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private const string Made = "made-up-word-kept-quiet";

    public static TheoryData<bool, int, bool> Both => new() { { true, 390, false }, { true, 390, true }, { false, 1440, false }, { true, 1440, true } };
    private static string Taken(string what, bool script, int width, bool dark) => $"{Named(what, script, width)}-{(dark ? "dark" : "light")}";

    [Theory, MemberData(nameof(Both))]
    public async Task Whoever_runs_foyer_gives_them_on_their_pages(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Foyer:RunBy=sam");
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        async Task SaveAsync()
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Expect(page.GetByText("Saved. It's in use within a few seconds.")).ToBeVisibleAsync();
            Assert.DoesNotContain(Made, await page.ContentAsync());
        }

        await page.GotoAsync($"{app.Address}running");
        await page.GetByRole(AriaRole.Link, new() { Name = "Nursery camera" }).ClickAsync();
        await page.GetByLabel("The camera's stream address").FillAsync("rtsp://192.0.2.20:554/stream");
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("viewer");
        await page.GetByLabel("Password").FillAsync(Made);
        await SaveAsync();
        await visit.LooksRightAsync(Taken("service-camera", script, width, dark));

        await page.GotoAsync($"{app.Address}running/services/station");
        await page.GetByLabel("The station gateway's address").FillAsync("http://192.0.2.30");
        await page.GetByLabel("The nursery's sensor (channel)").FillAsync("1");
        await SaveAsync();
        await visit.LooksRightAsync(Taken("service-station", script, width, dark));

        await page.GotoAsync($"{app.Address}running/services/gateway");
        await page.GetByLabel("LiteLLM's address").FillAsync("http://gateway.invalid:4000");
        await page.GetByLabel("Key").FillAsync(Made);
        var first = page.GetByRole(AriaRole.Group, new() { Name = "Model 1" });
        await first.GetByLabel("Name at LiteLLM").FillAsync("made-up-model");
        await first.GetByLabel("Who receives what's sent to it").FillAsync("A made-up company, nowhere");
        await SaveAsync();
        await visit.LooksRightAsync(Taken("service-gateway", script, width, dark));

        await page.GotoAsync($"{app.Address}running");
        await visit.LooksRightAsync(Taken("running-services", script, width, dark));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_the_servers_files_give_can_be_kept_here_instead(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Foyer:RunBy=sam", "--Camera:Source=rtsp://viewer:" + Made + "@192.0.2.20/stream");
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync($"{app.Address}running/services/camera");
        await visit.LooksRightAsync(Taken("service-from-files", script, width, dark));
        await page.GetByRole(AriaRole.Button, new() { Name = "Keep these here instead" }).ClickAsync();
        await Expect(page.GetByText("Foyer has its own copy.")).ToBeVisibleAsync();
        Assert.DoesNotContain(Made, await page.ContentAsync());
        await visit.LooksRightAsync(Taken("service-kept", script, width, dark));
    }
}
