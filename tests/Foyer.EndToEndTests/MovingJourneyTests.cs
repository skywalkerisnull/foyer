using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>ADR-0027: say where to and when, look at what will change, change it over, and take it back.</summary>
public sealed class MovingJourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task HomeAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.0, longitude = 150.0, town = "Gullhaven, Queensland" }, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task SayAsync(IPage page)
    {
        await Expect(page.GetByText("Somewhere that isn’t in the list")).ToBeVisibleAsync();
        await page.GetByLabel("Town", new() { Exact = true }).Last.FillAsync("Fernmere, Queensland");
        await page.GetByLabel("Latitude").FillAsync("-27");
        await page.GetByLabel("Longitude").FillAsync("153");
        await page.GetByLabel("When?").FillAsync(DateTime.UtcNow.AddDays(50).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Planned_looked_at_changed_over_and_taken_back(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await HomeAsync(foyer);
        var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script);
        await page.GotoAsync(foyer.Address + "setup");
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Get ready, then change over") }).ClickAsync();
        // One in another time zone is shown, says why, and can't be chosen.
        await page.GetByLabel("Town", new() { Exact = true }).FillAsync("Perth");
        await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();
        await Expect(page.GetByLabel("Perth, Western Australia")).ToBeDisabledAsync();
        await Expect(page.GetByText("by another clock, so Foyer can’t move you there yet")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "It isn’t in the list" }).ClickAsync();
        await SayAsync(page);
        // The other home's name is no name for this one, and nothing typed is lost by saying so.
        await page.GetByLabel("What will you call it?").FillAsync("Gullhaven");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("Give this one another name")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Latitude")).ToHaveValueAsync("-27");
        await page.GetByLabel("What will you call it?").FillAsync("");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("Nothing else changes until you say you’ve moved")).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "See what will change" }).ClickAsync();
        await Expect(page.Locator(".lead")).ToHaveTextAsync("Gullhaven to Fernmere. Nothing has changed yet.");
        await page.GetByRole(AriaRole.Button, new() { Name = "We’ve moved: change it all" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Welcome to Fernmere");
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Gullhaven") }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Gullhaven");
        await page.GetByRole(AriaRole.Link, new() { Name = "Moving home", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "We haven’t moved: take it back" }).ClickAsync();
        await Expect(page.GetByText("Home is Gullhaven again")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Not moving after all" }).ClickAsync();
        await Expect(page.GetByText("You’re not moving. Nothing was changed.")).ToBeVisibleAsync();
    }

    private Task<Arrangement> WithPartsAsync(params string[] extra) => Arrangement.StartAsync(services, false, ["mise", "feeding", "prospera", "potager", "tablinum"],
        () => [new Mise.Server.MiseModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, [.. extra, "--Push:Enabled=false"]);

    /// <summary>A few things in each app. Made up, like the towns.</summary>
    private static async Task ThingsAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        async Task<string> AddAsync(string path, object body)
        {
            using var answer = await api.PostAsJsonAsync(path, body, Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, $"{path} {said}");
            return System.Text.Json.JsonDocument.Parse(said).RootElement.GetProperty("id").GetString()!;
        }

        var due = DateTime.UtcNow.AddDays(9).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        object every = new { every = new { count = 3, unit = "UNIT_MONTHS" } };
        foreach (var (name, place, kind) in new[] { ("Dishwasher", "Kitchen", "APPLIANCE"), ("Fridge", "Kitchen", "APPLIANCE"), ("Stand mixer with the dough hook and both bowls", "Kitchen", "APPLIANCE"), ("Gutters", "Outside", "BUILDING"), ("Washing machine", "Laundry", "APPLIANCE") })
        {
            var thing = await AddAsync("/tablinum/v1/things", new { name, place, kind = "THING_KIND_" + kind });
            if (name is "Dishwasher" or "Gutters" or "Fridge") await AddAsync("/tablinum/v1/jobs", new { thingId = thing, name = name == "Gutters" ? "Clear the gutters" : "Wipe the seals", schedule = every, nextDue = due });
            if (name is "Dishwasher") await AddAsync($"/tablinum/v1/things/{thing}/papers", new { kind = "PAPER_KIND_MANUAL", name = "Manual", content = "%PDF-1.4\n%%EOF"u8.ToArray() });
        }

        await AddAsync("/tablinum/v1/trades", new { name = "Pip's Plumbing", does = "Plumber" });
        await AddAsync("/tablinum/v1/bins", new { name = "Red", lid = "#d5224f", count = 1, holds = "Rubbish", schedule = new { every = new { weeks = 1 } } });
        await AddAsync("/potager/v1/chores", new { kind = "CHORE_KIND_MOW", about = new { groundId = await AddAsync("/potager/v1/grounds", new { kind = "GROUND_KIND_LAWN", name = "Back lawn" }) }, when = new { repeat = new { every = new { count = 7, unit = "EVERY_UNIT_DAYS" } } } });
        await AddAsync("/mise/v1/takeaway-places", new { name = "Noodle Hut" });
        var area = await AddAsync("/potager/v1/areas", new { name = "Garden", widthCm = 900, lengthCm = 600 });
        foreach (var (name, kind, x) in new[] { ("Long bed", "BED_KIND_BED", 200), ("Herb box", "BED_KIND_RAISED", 600) })
            await AddAsync("/potager/v1/beds", new { name, kind, widthCm = 180, lengthCm = 90, placement = new { areaId = area, xCm = x, yCm = 100 } });
    }

    /// <summary>Some bills, for somebody who's been let in to Prospera.</summary>
    private async Task BillsAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        async Task<System.Text.Json.JsonElement> AskAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var answer = await api.SendAsync(request, Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, $"{path} {said}");
            return System.Text.Json.JsonDocument.Parse(said).RootElement.Clone();
        }

        static string Id(System.Text.Json.JsonElement of) => of.GetProperty("id").GetString()!;
        // The first in lets themselves in, then alex.
        var page = await SetupJourneyTests.SignedInAsync(browser, foyer);
        foreach (var person in (await AskAsync(HttpMethod.Get, "/v1/people")).GetProperty("people").EnumerateArray().OrderBy(p => p.GetProperty("name").GetString() == "alex"))
            await AskAsync(HttpMethod.Patch, $"/v1/people/{Id(person)}/access", new { changes = new { prospera = true } });
        await Arrangement.SettleAsync();
        var owner = Id(await AskAsync(HttpMethod.Post, "/prospera/v1/me:link", new { newDisplayName = "Tests" }));
        var account = Id(await AskAsync(HttpMethod.Post, "/prospera/v1/accounts", new { name = "Everyday", institution = "Made-up Bank", kind = "ACCOUNT_KIND_TRANSACTION", openingDate = new { year = 2026, month = 1, day = 1 }, owners = new[] { new { personId = owner, basisPoints = 10000 } } }));
        var bills = Id(await AskAsync(HttpMethod.Post, "/prospera/v1/categories", new { name = "Made-up bills", group = "Home", kind = "CATEGORY_KIND_SPENDING" }));
        foreach (var name in new[] { "Brightspark Energy", "Otter Mobile", "Puddle Water and Sewerage for the whole of the house" })
            await AskAsync(HttpMethod.Post, "/prospera/v1/recurring", new { name, kind = "RECURRING_KIND_BILL", accountId = account, categoryId = bills, amountCents = -5000, frequency = "FREQUENCY_MONTHLY", firstDue = new { year = 2027, month = 3, day = 1 }, matchText = name });

        await page.GotoAsync(foyer.Address + "prospera/choose");
        await page.Locator("form[action$='choose/link'] [name=person_id][value=new]").CheckAsync();
        await page.Locator("form[action$='choose/link'] [name=new_display_name]").FillAsync("Alex");
        await page.Locator("form[action$='choose/link']").GetByRole(AriaRole.Button).Last.ClickAsync();
        await Expect(page).Not.ToHaveURLAsync(new System.Text.RegularExpressions.Regex("choose"));
        await page.Context.CloseAsync();
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Room_by_room_what_stays_is_kept_with_the_old_home(bool script)
    {
        await using var foyer = await WithPartsAsync("--Home:FirstIn=alex");
        await HomeAsync(foyer);
        await ThingsAsync(foyer);
        var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script);
        await page.GotoAsync(foyer.Address + "moving?typed=1");
        await SayAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "What’s coming with you?" }).ClickAsync();
        await Expect(page.GetByText("0 of 9 sorted")).ToBeVisibleAsync();

        // The garden first, with what's likely chosen already.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Garden" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Group, new() { NameRegex = new("^Long bed") }).GetByLabel("Stays")).ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Group, new() { NameRegex = new("^Herb box") }).GetByLabel("Comes with us").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save, then Kitchen" }).ClickAsync();
        await Expect(page.GetByText("2 of 9 sorted")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Group, new() { NameRegex = new("^Dishwasher") }).GetByLabel("Sold or gone").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save, and the rest come with us" }).ClickAsync();
        await Expect(page.GetByText("5 of 9 sorted")).ToBeVisibleAsync();
        // Changing your mind, until the day.
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Rooms" }).GetByRole(AriaRole.Link, new() { NameRegex = new("^Kitchen") }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Group, new() { NameRegex = new("^Fridge") }).GetByLabel("Comes with us")).ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Rooms" }).GetByRole(AriaRole.Link, new() { NameRegex = new("^Takeaway") }).ClickAsync();
        await page.GetByRole(AriaRole.Group, new() { NameRegex = new("^Noodle Hut") }).GetByLabel("Not any more").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Save, then") }).ClickAsync();
        await Expect(page.GetByText("6 of 9 sorted")).ToBeVisibleAsync();

        await page.GotoAsync(foyer.Address + "moving/preview");
        await Expect(page.GetByText("2 things that stay").Or(page.GetByText("1 thing that stays"))).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "We’ve moved: change it all" }).ClickAsync();
        await Expect(page.GetByText("Draw the new garden")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Gullhaven") }).ClickAsync();
        await Expect(page.GetByText("Noodle Hut")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Manual" })).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "tablinum/things");
        await Expect(page.GetByText("Fridge")).ToBeVisibleAsync();
        await Expect(page.GetByText("Dishwasher")).Not.ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "moving");
        await page.GetByRole(AriaRole.Button, new() { Name = "We haven’t moved: take it back" }).ClickAsync();
        await Expect(page.GetByText("Home is Gullhaven again")).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "tablinum/things");
        await Expect(page.GetByText("Dishwasher")).ToBeVisibleAsync();
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Jobs_are_ticked_off_one_by_one(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await HomeAsync(foyer);
        var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script);
        await page.GotoAsync(foyer.Address + "moving?typed=1");
        await SayAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Moving jobs") }).ClickAsync();
        await page.GetByLabel("Hand over the keys").UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add the ticked ones" }).First.ClickAsync();
        await Expect(page.GetByText("0 of 8 done")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Done: Book movers or a truck" }).ClickAsync();
        await Expect(page.GetByText("1 of 8 done")).ToBeVisibleAsync();
        // Its name opens the rest of it, with a script or without.
        await page.GetByText("Have the mail sent on").ClickAsync();
        var mail = page.Locator(".job", new() { HasText = "Have the mail sent on" });
        await mail.GetByLabel("Note").FillAsync("At the post office");
        await mail.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("At the post office")).ToBeVisibleAsync();
        // On the calendar the jobs can be off and the day still there.
        await page.GotoAsync(foyer.Address + "calendar/shows");
        await Expect(page.GetByRole(AriaRole.Switch, new() { NameRegex = new("^Moving home") })).ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Switch, new() { NameRegex = new("^Jobs for the move") }).UncheckAsync();
        // With a script it's saved as it's pressed.
        if (!script) await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("Saved.")).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Switch, new() { NameRegex = new("^Jobs for the move") })).Not.ToBeCheckedAsync();
        await page.GotoAsync(foyer.Address + "moving/jobs");
        await page.Locator("#name-new").FillAsync("The piano teacher");
        await page.GetByLabel("It’s someone to tell you’ve moved").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();
        await Expect(page.GetByText("1 of 9 done")).ToBeVisibleAsync();
        await page.GetByText("The piano teacher").ClickAsync();
        await page.Locator(".job", new() { HasText = "The piano teacher" }).GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(page.GetByText("The piano teacher")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Its_pages_fit_a_phone_and_a_computer()
    {
        await using var foyer = await WithPartsAsync("--Home:FirstIn=test-parent", "--Foyer:RunBy=alex,test-parent");
        await HomeAsync(foyer);
        await ThingsAsync(foyer);
        await BillsAsync(foyer);
        using (var api = await foyer.ApiAsync("parent")) (await api.PutAsJsonAsync("/v1/running/services/station", new { values = new { address = "http://192.168.7.9", channel = "1" } }, Ct)).EnsureSuccessStatusCode();
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (320, ColorScheme.Light), (1440, ColorScheme.Light), (1440, ColorScheme.Dark) })
        {
            var page = await SetupJourneyTests.SignedInAsync(browser, foyer, scheme: scheme, width: width);
            async Task SeeAsync(string name)
            {
                await SetupJourneyTests.FitsAsync(page);
                await SetupJourneyTests.ShotAsync(page, $"{name}-moving-{width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
            }

            await page.GotoAsync(foyer.Address + "moving");
            await page.GetByLabel("Town", new() { Exact = true }).FillAsync("Port");
            await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();
            // Ten bigger ones have another clock, and it's first all the same.
            await Expect(page.Locator(".pick").First).ToContainTextAsync("Port Douglas");
            await SeeAsync("find");
            await page.GetByLabel("Town", new() { Exact = true }).FillAsync("Perth");
            await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();
            await Expect(page.GetByText("by another clock")).ToBeVisibleAsync();
            await SeeAsync("none");
            await page.GotoAsync(foyer.Address + "moving?typed=1");
            await SayAsync(page);
            await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Expect(page.GetByText("Nothing else changes")).ToBeVisibleAsync();
            await SeeAsync("coming");
            await page.GotoAsync(foyer.Address + "moving/jobs");
            await Expect(page.GetByText("From your bills")).ToBeVisibleAsync();
            await SeeAsync("jobs");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add the ticked ones" }).First.ClickAsync();
            // Each press is waited for: one pressed while the page before is still going takes its place.
            await Expect(page.GetByText("0 of 10 done")).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Add the ticked ones" }).Last.ClickAsync();
            await Expect(page.GetByText("0 of 17 done")).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Done: Book movers or a truck" }).ClickAsync();
            await Expect(page.GetByText("1 of 17 done")).ToBeVisibleAsync();
            await page.GetByText("Have the mail sent on").ClickAsync();
            await SeeAsync("jobs2");
            await page.GotoAsync(foyer.Address + "calendar/shows");
            await Expect(page.GetByRole(AriaRole.Switch, new() { NameRegex = new("^Moving home") })).ToBeVisibleAsync();
            await SetupJourneyTests.ShotAsync(page, $"shows-moving-{width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
            await page.GotoAsync(foyer.Address + "moving/things?room=Kitchen");
            await page.GetByRole(AriaRole.Group, new() { NameRegex = new("^Dishwasher") }).GetByLabel("Stays").CheckAsync();
            await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Save, then") }).ClickAsync();
            await Expect(page.GetByText("Saved.")).ToBeVisibleAsync();
            await page.GotoAsync(foyer.Address + "moving/things?room=Kitchen");
            await SeeAsync("things");
            await page.GotoAsync(foyer.Address + "moving/preview");
            await SeeAsync("preview");
            await page.GetByRole(AriaRole.Button, new() { Name = "We’ve moved: change it all" }).ClickAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("Welcome to Fernmere");
            await SeeAsync("moved");
            await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Gullhaven Until") }).ClickAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("Gullhaven");
            await SeeAsync("lived");
            await page.GotoAsync(foyer.Address + "moving");
            await page.GetByRole(AriaRole.Button, new() { Name = "We haven’t moved: take it back" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Not moving after all" }).ClickAsync();
            await Expect(page.GetByText("You’re not moving")).ToBeVisibleAsync();
            await page.Context.CloseAsync();
        }
    }
}
