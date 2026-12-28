using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class RecordsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Recording_and_looking_back(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Notes = "3 mL\nwith food", Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Infacol", IntervalHours = 4 });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(1) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 3.4, LengthCm = 50, Time = Rest.Ago(24 * 89) });
        for (var day = 0; day < 9; day++)
        {
            await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = day != 4, Notes = day == 2 ? "Very sleepy" : "", Time = Rest.Ago(24 * day + 2) });
            await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(24 * day + 12), EndTime = Rest.Ago(24 * day + 4.5) });
            await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(24 * day + 2), EndTime = Rest.Ago(24 * day + 1.25) });
        }

        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await OpenAsync(page, "Measure");
        await page.GetByLabel("Weight, kg", new() { Exact = true }).FillAsync("6.12");
        await visit.LooksRightAsync(Named("measure", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("6.12 kg");
        await OpenAsync(page, "Event");
        await page.GetByLabel("What happened").FillAsync("First laugh");
        await visit.LooksRightAsync(Named("event", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("First laugh");

        foreach (var (name, sees) in (ValueTuple<string, string>[])[("Medicines", "At least 4h apart"), ("Vitamin D", "in a row"), ("Sleep", "a day"), ("Observations", "Very sleepy"), ("Formula guide", "mL a feed")])
        {
            await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "More", Level = 1 })).ToBeVisibleAsync();
            if (name == "Medicines") await visit.LooksRightAsync(Named("more", script, width));
            await page.Locator("#main").GetByRole(AriaRole.Link, new() { Name = name, Exact = true }).ClickAsync();
            await Expect(page.Locator("#main")).ToContainTextAsync(sees);
            await visit.LooksRightAsync(Named("page-" + name.Replace(' ', '-').ToLowerInvariant(), script, width));
        }

        await page.GotoAsync(app.Address + $"feeding/medicines/{medicine.Id}");
        await visit.LooksRightAsync(Named("medicine-change", script, width));
        await page.GotoAsync(app.Address + "feeding/formula");
        await visit.LooksRightAsync(Named("formula-boxes", script, width));
        await page.GotoAsync(app.Address + "feeding/medicines/new");
        await page.GetByLabel("Name").FillAsync("Nurofen");
        await page.GetByLabel("Hours between doses, at least", new() { Exact = true }).FillAsync("6");
        await visit.LooksRightAsync(Named("medicine-new", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#medicines")).ToContainTextAsync("Nurofen");
    }
}
