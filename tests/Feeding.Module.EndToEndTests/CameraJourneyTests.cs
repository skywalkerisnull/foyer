using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Module.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class CameraJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task The_camera_and_the_room(bool script, int width, bool dark)
    {
        await using var gateway = await CameraGateway.StartAsync();
        gateway.Answer = 404; // The camera is unplugged.
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1", "--Camera:Gateway=" + gateway.Address);
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.Add(new EnvironmentReading { RecordedAt = DateTime.UtcNow.AddMinutes(-3), Channel = 1, SensorName = "Nursery", TemperatureCelsius = 20.4m, HumidityPercent = 48 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        visit.Failing = "/feeding/camera/whep";
        var page = visit.Page;
        await Expect(page.Locator("#room")).ToContainTextAsync("20.4 °C");
        await page.GotoAsync($"{app.Address}feeding/camera");
        await Expect(page.Locator("[data-said]")).ToHaveTextAsync(script ? "The camera isn't answering. Trying again." : "The camera needs JavaScript.");
        await visit.LooksRightAsync(Named("camera", script, width));
        if (!script) return;
        // Left: it stops asking.
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Charts" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Charts", Level = 1 })).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(2000);
        var asked = gateway.Asked.Count;
        await page.WaitForTimeoutAsync(5000);
        Assert.Equal(asked, gateway.Asked.Count);
    }

    [Fact]
    public async Task The_rooms_next_reading_takes_only_its_own_place()
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1", "--Camera:Gateway=http://127.0.0.1:9/nursery/whep");
        async Task ReadAsync(decimal degrees)
        {
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
            db.Add(new EnvironmentReading { RecordedAt = DateTime.UtcNow, Channel = 1, SensorName = "Nursery", TemperatureCelsius = degrees, HumidityPercent = 48 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await ReadAsync(20.4m);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false, DateTime.UtcNow);
        var page = visit.Page;
        await Expect(page.Locator("#room")).ToContainTextAsync("20.4 °C");
        await ReadAsync(21.7m);
        // Today fetching itself just before may put the older reading back, until the next is asked for.
        for (var round = 0; round < 3 && !(await page.Locator("#room").InnerTextAsync()).Contains("21.7", StringComparison.Ordinal); round++)
        {
            await page.Clock.FastForwardAsync(301_000);
            await page.WaitForLoadStateAsync(Microsoft.Playwright.LoadState.NetworkIdle);
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        await Expect(page.Locator("#room")).ToContainTextAsync("21.7 °C");
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        await Expect(page.Locator("nav.tabs")).ToBeVisibleAsync();
    }
}
