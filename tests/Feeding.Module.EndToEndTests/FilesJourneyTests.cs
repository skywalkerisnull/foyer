using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class FilesJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task The_babys_details_are_kept_and_said_back(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/more");
        await page.GetByRole(AriaRole.Link, new() { Name = "The baby" }).ClickAsync();
        await Expect(page.GetByText("There's no date of birth yet")).ToBeVisibleAsync();
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Wren");
        await page.GetByLabel("Date of birth").FillAsync(DateTime.UtcNow.AddYears(2).ToString("yyyy-MM-dd"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        // Refused, with what was typed still there.
        await Expect(page.GetByLabel("Date of birth")).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(page.GetByLabel("Name", new() { Exact = true })).ToHaveValueAsync("Wren");
        await visit.LooksRightAsync(Named("baby-refused", script, width));
        await page.GetByLabel("Date of birth").FillAsync(DateTime.UtcNow.AddDays(-200).ToString("yyyy-MM-dd"));
        await page.GetByRole(AriaRole.Radio, new() { Name = "Female", Exact = true }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Wren", Level = 1 })).ToBeVisibleAsync();
        await Expect(page.Locator("main .hero")).ToContainTextAsync("6 months");
        await visit.LooksRightAsync(Named("baby", script, width));
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Records_go_out_as_a_file_and_come_in_again(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync())
        {
            await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(2), Ebm = true, EbmMl = 120 });
            await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.Ago(1), Wet = NappySize.Large });
        }

        string file;
        await using (var visit = await Visit.StartAsync(Browsers, app, script, width, dark))
        {
            var page = visit.Page;
            await page.GotoAsync(app.Address + "feeding/more");
            await page.GetByRole(AriaRole.Link, new() { Name = "Files" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Files", Level = 1 })).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "All days" })).ToHaveAttributeAsync("aria-pressed", "true");
            await page.GetByRole(AriaRole.Radio, new() { Name = "Nappies", Exact = true }).CheckAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "7 days", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "7 days", Exact = true })).ToHaveAttributeAsync("aria-pressed", "true");
            await Expect(page.GetByText("2 entries")).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Radio, new() { Name = "Nappies", Exact = true })).ToBeCheckedAsync();
            // Enter in a box counts again, and downloads nothing.
            await page.GetByLabel("To", new() { Exact = true }).FillAsync(DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-dd"));
            await page.GetByLabel("To", new() { Exact = true }).PressAsync("Enter");
            await Expect(page.GetByText("0 entries")).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "All days" }).ClickAsync();
            await Expect(page.GetByText("2 entries")).ToBeVisibleAsync();
            await visit.LooksRightAsync(Named("files", script, width));
            // The lower half of it.
            await page.GetByRole(AriaRole.Button, new() { Name = "Download for Excel" }).ScrollIntoViewIfNeededAsync();
            await visit.LooksRightAsync(Named("files-out", script, width));
            await page.GetByRole(AriaRole.Heading, new() { Name = "What's kept" }).ScrollIntoViewIfNeededAsync();
            await Expect(page.GetByText("2 kept, 0 deleted")).ToBeVisibleAsync();
            await page.Locator("#kept .li").Last.ScrollIntoViewIfNeededAsync();
            await visit.LooksRightAsync(Named("files-kept", script, width));
            var table = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Download", Exact = true }).ClickAsync());
            Assert.EndsWith(".csv", table.SuggestedFilename);
            var book = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Download for Excel" }).ClickAsync());
            Assert.EndsWith(".xlsx", book.SuggestedFilename);
            var all = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Download everything" }).ClickAsync());
            Assert.EndsWith(".json", all.SuggestedFilename);
            using var reader = new StreamReader(await all.CreateReadStreamAsync());
            file = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Files", Level = 1 })).ToBeVisibleAsync();
        }

        // Another household's Foyer, with nothing in it.
        await using var empty = await FeedingApp.StartAsync(Containers);
        await using var other = await Visit.StartAsync(Browsers, empty, script, width, dark);
        var there = other.Page;
        await there.GotoAsync(empty.Address + "feeding/files");
        await there.GetByRole(AriaRole.Button, new() { Name = "Look at it" }).ClickAsync();
        await Expect(there.GetByText("Choose a file.")).ToBeVisibleAsync();
        await there.GetByLabel("A file taken out here").SetInputFilesAsync(new FilePayload { Name = "everything.json", MimeType = "application/json", Buffer = System.Text.Encoding.UTF8.GetBytes(file) });
        await there.GetByRole(AriaRole.Button, new() { Name = "Look at it" }).ClickAsync();
        await Expect(there.GetByRole(AriaRole.Button, new() { Name = "Bring in 2" })).ToBeVisibleAsync();
        await Expect(there.GetByRole(AriaRole.Button, new() { Name = "Download", Exact = true })).ToHaveCountAsync(0);
        await other.LooksRightAsync(Named("files-found", script, width));
        await there.GetByRole(AriaRole.Button, new() { Name = "Bring in 2" }).ClickAsync();
        await Expect(there.GetByText("2 brought in")).ToBeVisibleAsync();
        await other.LooksRightAsync(Named("files-in", script, width));
        // A table with a row that can't be right: it's said which and why, and the rest comes in.
        await there.GetByLabel("A file taken out here").SetInputFilesAsync(new FilePayload { Name = "nappies.csv", MimeType = "text/csv", Buffer = "When,Wet,Dirty,Bowels,Colour,Notes\n2026-12-01 10:00,L,,,,\n2026-12-01 11:00,Soaked,,,,\n"u8.ToArray() });
        await there.GetByRole(AriaRole.Button, new() { Name = "Look at it" }).ClickAsync();
        await Expect(there.GetByText("Nappies, row 3: Wet can't be Soaked.")).ToBeVisibleAsync();
        await other.LooksRightAsync(Named("files-rows", script, width));
        await there.GetByRole(AriaRole.Button, new() { Name = "Bring in 1" }).ClickAsync();
        await Expect(there.GetByText("1 brought in")).ToBeVisibleAsync();
        await there.GotoAsync(empty.Address + "feeding");
        await Expect(there.GetByText("120").First).ToBeVisibleAsync();
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task What_was_deleted_long_ago_is_cleared_out_once_the_word_is_typed(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            DateTime At(int days) => DateTime.UtcNow.AddDays(-days);
            db.AddRange(new Feeding.Models.FeedingEntry { DateTime = At(60), IsBF = true, IsDeleted = true, DeletedAt = At(40) }, new Feeding.Models.FeedingEntry { DateTime = At(50), IsBF = true });
            db.Add(new Feeding.Models.Solids.SolidFoodLog { Food = new() { Name = "Egg", IsDeleted = true, DeletedAt = At(40) }, LogDate = DateOnly.FromDateTime(At(50)), LoggedAt = At(50) });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/files");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "What's kept" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Clear out" })).ToHaveCountAsync(0);
        await app.GiveAsync("feeding.clear", "sam");
        await page.GotoAsync(app.Address + "feeding/files");
        await page.GetByRole(AriaRole.Link, new() { Name = "Clear out what was deleted long ago" }).ClickAsync();
        await Expect(page.GetByText("1 stays: something kept still points to it")).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("files-clear", script, width));
        await page.GetByLabel("Type DELETE").FillAsync("yes");
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear them out for good" }).ClickAsync();
        await Expect(page.GetByLabel("Type DELETE")).ToHaveAttributeAsync("aria-invalid", "true");
        await visit.LooksRightAsync(Named("files-clear-refused", script, width));
        await page.GetByLabel("Type DELETE").FillAsync("DELETE");
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear them out for good" }).ClickAsync();
        await Expect(page.GetByText("1 cleared out for good")).ToBeVisibleAsync();
        await Expect(page.GetByText("2 kept, 1 deleted")).ToBeVisibleAsync();
        await page.GotoAsync(app.Address + "feeding/files/clear");
        await Expect(page.GetByText("Nothing was deleted over 30 days ago that can go.")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Type DELETE")).ToHaveCountAsync(0);
    }
}
