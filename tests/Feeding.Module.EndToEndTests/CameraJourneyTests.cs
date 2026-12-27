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
}
