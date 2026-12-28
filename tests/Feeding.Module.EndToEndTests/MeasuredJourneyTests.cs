using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>How something was measured, and which kind each entry is, wherever they're looked at.</summary>
public class MeasuredJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Saying_how_it_was_measured(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/measurement");
        if (script) await page.GetByRole(AriaRole.Button, new() { Name = "Length", Exact = true }).ClickAsync();
        await page.GetByLabel("Weight, kg", new() { Exact = true }).FillAsync("6.12");
        await page.GetByLabel("Length, cm", new() { Exact = true }).FillAsync("61");
        await page.GetByText("Which scales?").ClickAsync();
        await page.GetByText("How it was measured").ClickAsync();
        await Expect(page.Locator("[name=scale][value='0']")).ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Group, new() { Name = "Scales" }).GetByRole(AriaRole.Radio, new() { Name = "Hospital" }).CheckAsync();
        await page.GetByRole(AriaRole.Group, new() { Name = "The baby was" }).GetByRole(AriaRole.Radio, new() { Name = "Lying" }).CheckAsync();
        await visit.LooksRightAsync(Named("measure-how", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        var made = Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
        Assert.Equal((ScaleKind.Hospital, LengthMethod.Unspecified, LengthPosture.Lying), (made.Scale, made.LengthMethod, made.LengthPosture));

        // Opened again: what was said is in sight.
        await page.GotoAsync($"{app.Address}feeding/timeline/measurement/{made.Id}");
        await Expect(page.Locator("[name=scale][value='3']")).ToBeCheckedAsync();
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Scales" })).ToBeVisibleAsync();
        await Expect(page.Locator("[name=length_method][value='0']")).ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("measure-how-change", script, width));

        await page.GotoAsync(app.Address + "feeding/log/measurement");
        if (script) await page.GetByRole(AriaRole.Button, new() { Name = "Temperature", Exact = true }).ClickAsync();
        await page.GetByLabel("Temperature, °C", new() { Exact = true }).FillAsync("37.1");
        await page.GetByText("How warm the room was").ClickAsync();
        var room = page.GetByLabel("Room, °C", new() { Exact = true });
        // Nothing is there until someone puts it there.
        await Expect(room).ToHaveValueAsync("");
        if (script)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "More: Room, °C" }).ClickAsync();
            await Expect(room).ToHaveValueAsync("22.0");
            await page.GetByRole(AriaRole.Button, new() { Name = "Less: Room, °C" }).ClickAsync();
        }
        else await room.FillAsync("21.5");
        await visit.LooksRightAsync(Named("measure-room", script, width));
        // Nor is it put away where it wouldn't be sent.
        if (script)
        {
            await page.GetByLabel("Temperature, °C", new() { Exact = true }).FillAsync("");
            await page.GetByRole(AriaRole.Button, new() { Name = "Weight", Exact = true }).ClickAsync();
            await Expect(page.GetByText("A temperature is recorded by itself. Save or clear it first.")).ToBeVisibleAsync();
            await Expect(room).ToBeVisibleAsync();
            await Button(page, "Save").ClickAsync();
            await Expect(page.GetByText("Enter the baby's temperature too, or clear the room's.")).ToBeVisibleAsync();
            await Expect(room).ToHaveValueAsync("21.5");
            await page.GetByLabel("Temperature, °C", new() { Exact = true }).FillAsync("37.1");
        }

        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        Assert.Equal(21.5, (await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements.Single(m => m.HasTemperatureC).RoomTemperatureC);
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Each_kind_by_its_own_mark(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        Google.Protobuf.WellKnownTypes.Timestamp At(int hour) => Rest.At($"2026-07-02T{hour:00}:10+10:00");
        var words = new[] { "First laugh", "Bumped head", "Six month needles", "Moved to the cot" };
        for (var n = 0; n < 4; n++) await api.PostAsync<Event>("events", new Event { Title = words[n], Category = (EventCategory)(n + 1), Notes = n == 1 ? "On the side of the cot, and cried for a minute" : "", Time = At(8 + 2 * n) });
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37.2, Time = At(17) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.85, LengthCm = 67, HeadCm = 43.1, Time = At(19) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.9, Time = At(21) });
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Breast = true, BreastMinutes = 12, VitaminD = true, Time = At(7) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Medium, Dirty = NappySize.Small, Colour = NappyColour.Yellow, Time = At(15) });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = At(1), EndTime = At(5) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        // Past the eight seconds.
        await visit.Page.WaitForTimeoutAsync(8_000);
        foreach (var view in (string[])["list", "ribbon", "lanes"])
        {
            await visit.Page.GotoAsync($"{app.Address}feeding/timeline?from=2026-07-02&day=2026-07-02&view={view}");
            await Expect(visit.Page.Locator("section[data-day]")).ToHaveCountAsync(1);
            await visit.LooksRightAsync(Named("kinds-" + view, script, width));
        }

        // Every icon it names is one there is.
        await visit.Page.GotoAsync($"{app.Address}feeding/timeline?from=2026-07-02&day=2026-07-02&view=list");
        Assert.Empty(await visit.Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('#main svg use')].map(u => u.getAttribute('href')).filter(h => !document.querySelector(h))"));
        await visit.Page.GotoAsync($"{app.Address}feeding/timeline?from=2026-06-02&day=2026-06-04&view=list");
        await Expect(visit.Page.GetByText("Nothing in this view.")).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("kinds-nothing", script, width));
    }

    [Theory, InlineData(390, false, false), InlineData(1280, true, true)]
    public async Task One_only_just_recorded_stands_out_for_eight_seconds(int width, bool dark, bool still)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Medium, Time = Rest.Ago(0.2) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        if (still) await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await page.GotoAsync(app.Address + "feeding/timeline?view=list");
        await visit.ListeningAsync();
        // By someone else, while this is open.
        var made = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Time = Rest.Ago(0.1) });
        var row = page.Locator($"[data-entry=feed-{made.Id}]");
        await Expect(row.GetByText("Just now")).ToBeVisibleAsync();
        await visit.LooksRightAsync($"just-now-{width}");
        // Whoever wants nothing moving has it there, and then not there.
        Assert.Equal(still ? "fd-gone" : "fd-fade", await row.EvaluateAsync<string>("e => getComputedStyle(e, '::before').animationName"));
        // Drawn again part of the way through, it isn't eight seconds more.
        await page.WaitForTimeoutAsync(3_000);
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Time = Rest.Ago(0.05) });
        await Expect(page.GetByText("Just now")).ToHaveCountAsync(2);
        await Expect(row.GetByText("Just now")).ToBeHiddenAsync(new() { Timeout = 6_000 });
        await Expect(row).ToBeVisibleAsync();
        await Expect(page.GetByText("Just now").First).ToBeHiddenAsync(new() { Timeout = 9_000 });
    }

    /// <summary>As the sensor is read: every five minutes, with an hour it was silent.</summary>
    [Theory, InlineData(390, true), InlineData(1280, false)]
    public async Task The_nursery_five_minutes_at_a_time(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1");
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            for (var n = 0; n < 12 * 24 * 31; n++)
                if (n is < 60 or > 72) db.Add(new EnvironmentReading { RecordedAt = DateTime.UtcNow.AddMinutes(-5 * n), Channel = 1, SensorName = "Nursery", TemperatureCelsius = 20.5m + (decimal)Math.Round(1.8 * Math.Sin(n / 46d) + 0.2 * Math.Sin(n * 1.7), 1) });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        foreach (var (range, each) in new[] { ("24h", "5 minutes"), ("7", "15 minutes"), ("30", "1 hour") })
        {
            await visit.Page.GotoAsync($"{app.Address}feeding/charts/nursery?range={range}");
            await Expect(visit.Page.GetByText($"average of {each}")).ToBeVisibleAsync();
            await visit.LooksRightAsync($"nursery-{range}-{width}");
        }
    }
}
