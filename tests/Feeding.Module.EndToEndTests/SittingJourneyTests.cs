using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class SittingJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static ILocator Food(IPage page, string name) => page.GetByRole(AriaRole.Checkbox, new() { Name = name });

    private static ILocator Saves(IPage page) => page.Locator("button.saves:visible");
    private static ILocator Also(IPage page, string name) => page.Locator("#also-for").GetByLabel(name, new() { Exact = true });

    private static async Task<int> NamedAsync(HttpClient api, params string[] names)
    {
        await api.PutAsync<Baby>("baby", new Baby { Name = names[0] });
        var second = 0;
        foreach (var name in names[1..])
        {
            var id = (await api.PostAsync<Baby>("babies", new Baby { Name = name, ClientId = Rest.NewId() })).Id;
            if (second == 0) second = id;
        }

        return second;
    }

    [Theory, InlineData(390), InlineData(320), InlineData(1280)]
    public async Task Save_says_everyone_it_saves_for_as_theyre_ticked(int width)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var egg = (await api.FoodAsync("Egg")).Id;
        var jay = await NamedAsync(api, "Wren", "Jay", "Ash");
        await api.PostAsync<Reaction>($"reactions?time_zone=UTC&baby_id={jay}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg }, Time = Rest.Ago(30) });
        await app.SetAsync("feeding.feeds_logged", "food");
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/solids?baby=1");
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren");
        await Also(page, "Jay").CheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren and Jay");
        await Also(page, "Ash").CheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren, Jay and Ash");
        await Also(page, "Ash").UncheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren and Jay");

        // Milk by itself is saved for the form's own child alone.
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren");
        await Food(page, "Egg").First.CheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren and Jay");
        await visit.LooksRightAsync($"save-names-{width}");

        // Refused, it's drawn with what's still ticked.
        await Saves(page).ClickAsync();
        await Expect(page.Locator("#also-for")).ToContainTextAsync("Jay: A reaction to Egg is recorded");
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren and Jay");

        // And the same in the sheet.
        await page.GotoAsync(app.Address + "feeding/today?baby=1");
        await page.Locator(".quick").GetByRole(AriaRole.Link, new() { Name = "Food and milk" }).ClickAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren");
        await Also(page, "Jay").CheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync("Save for Wren and Jay");
    }

    [Theory, InlineData(320, "Maximiliana-Rose", "Bartholomew-James"), InlineData(390, "Wren", "Jay", "Ash", "Kit"), InlineData(1280, "Wren", "Jay", "Ash", "Kit", "Lou")]
    public async Task Too_many_or_too_long_to_name_are_counted(int width, params string[] names)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, names);
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, true);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/solids?baby=1");
        foreach (var name in names[1..]) await Also(page, name).CheckAsync();
        await Expect(Saves(page)).ToHaveTextAsync($"Save for {names.Length} children");
        await visit.LooksRightAsync($"save-counted-{width}");
    }

    [Fact]
    public async Task Without_the_script_Save_names_nobody_where_others_may_be_ticked()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Wren", "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, false, 320, false);
        await visit.Page.GotoAsync(app.Address + "feeding/log/solids?baby=1");
        await Also(visit.Page, "Jay").CheckAsync();
        await Expect(Saves(visit.Page)).ToHaveTextAsync("Save");
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task What_two_children_ate_is_recorded_for_both_and_asked_about_first(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var egg = (await api.FoodAsync("Egg")).Id;
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var jay = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        await api.PostAsync<Reaction>($"reactions?time_zone=UTC&baby_id={jay}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg }, Time = Rest.Ago(30) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        foreach (var (at, name) in new[] { ("feeding/log/solids?baby=1", "also-for"), ("feeding/solids/plan/2031-05-04/lunch?baby=1", "plan-also-for") })
        {
            await page.GotoAsync(app.Address + at);
            await Food(page, "Egg").First.CheckAsync();
            await Expect(Food(page, "Jay")).Not.ToBeCheckedAsync();
            await Food(page, "Jay").CheckAsync();
            await Button(page, "Save").ClickAsync();
            await Expect(page.Locator("#also-for")).ToContainTextAsync("Jay: A reaction to Egg is recorded");
            await visit.LooksRightAsync(Named(name, script, width));
            await YesAsync(Food(page, "Save it for Jay anyway"));
            await Button(page, "Save").ClickAsync();
            if (name == "also-for") await Expect(page.Locator("#today")).ToBeVisibleAsync();
            else await Expect(page.Locator(".done")).ToContainTextAsync("Saved for Wren and Jay");
        }

        foreach (var baby in (int[])[1, jay])
            Assert.Single((await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&baby_id={baby}")).Servings);
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Whats_been_eaten_is_put_right_and_a_reaction_logged_from_it(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var foods = new List<int>();
        foreach (var name in (string[])["Pear", "Yoghurt", "Scrambled egg", "Sweet potato", "Banana"]) foods.Add((await api.FoodAsync(name)).Id);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(26), TimeZone = "Australia/Brisbane", MealOfDay = MealOfDay.Lunch, FoodIds = { foods.Take(4) } });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/solids");
        await page.Locator("#live-week").ScrollIntoViewIfNeededAsync();
        await visit.LooksRightAsync(Named("solids-week", script, width));

        // It was banana, and not pear.
        await page.Locator("#live-week").GetByRole(AriaRole.Link, new() { Name = "Change Lunch" }).ClickAsync();
        await Expect(Food(page, "Pear")).ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("sitting", script, width));
        await Food(page, "Pear").UncheckAsync();
        await Food(page, "Banana").CheckAsync();
        await page.GetByLabel("Notes").FillAsync("Half of it");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator(".done")).ToContainTextAsync("Saved, with less in it");
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Banana");
        await Expect(page.Locator("#live-week")).Not.ToContainTextAsync("Pear");
        await visit.LooksRightAsync(Named("sitting-saved", script, width));
        await Button(page, "Put it back").ClickAsync();
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Pear");

        // One of them didn't agree with them.
        await page.Locator("#live-week").GetByRole(AriaRole.Link, new() { Name = "Log a reaction to Yoghurt" }).ClickAsync();
        await Expect(Food(page, "Yoghurt")).ToBeCheckedAsync();
        await Expect(Food(page, "Pear")).Not.ToBeCheckedAsync();
        await page.GetByLabel("What did you see?").FillAsync("Hives");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Mild" }).CheckAsync();
        await visit.LooksRightAsync(Named("reaction-from-food", script, width));
        await Button(page, "Save").ClickAsync();
        // The sheet closes over the page it was opened on.
        if (script) await Expect(page.Locator("#said")).ToContainTextAsync("Reaction recorded");
        else await Expect(page.Locator("#today")).ToBeVisibleAsync();
        await page.GotoAsync(app.Address + "feeding/reactions");
        await Expect(page.Locator("#live-reactions")).ToContainTextAsync("Yoghurt");
        await visit.LooksRightAsync(Named("reactions-count", script, width));

        await page.GotoAsync(app.Address + "feeding/solids");
        await page.Locator("#live-week").GetByRole(AriaRole.Link, new() { Name = "Yoghurt", Exact = true }).ClickAsync();
        // Any one of them opens them all, and its own time and notes are a press further.
        await Expect(Food(page, "Pear")).ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("sitting-from-food", script, width));
        await page.Locator("a[href*='alone=true']", new() { HasText = "Yoghurt" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("This page changes only Yoghurt");
        await visit.LooksRightAsync(Named("eaten-with", script, width));
        await page.GetByRole(AriaRole.Link, new() { Name = "Add or take off foods" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("It stays, whatever is changed here");
        await Button(page, "Delete").ClickAsync();
        await Expect(page.Locator("#live-week")).Not.ToContainTextAsync("Yoghurt");
        await Button(page, "Undo").ClickAsync();
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Yoghurt");
    }

    /// <summary>A link in the sheet puts another form there, so what was changed is asked about first.</summary>
    [Fact]
    public async Task What_was_changed_in_the_sheet_isnt_lost_to_a_link_in_it()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { pear.Id }, TimeZone = "Australia/Sydney", Time = Rest.Ago(0.5) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/timeline?view=list");
        await page.Locator("#live-days").GetByRole(AriaRole.Link, new() { Name = "Pear" }).ClickAsync();
        var (notes, link) = (page.Locator("#log [name=notes]"), page.Locator("#log").GetByRole(AriaRole.Link, new() { Name = "Log a reaction" }));
        await notes.FillAsync("Half of it");
        var asked = new List<string>();
        var stay = true;
        page.Dialog += async (_, d) => { asked.Add(d.Message); await (stay ? d.DismissAsync() : d.AcceptAsync()); };
        await link.ClickAsync();
        await Expect(notes).ToHaveValueAsync("Half of it");
        Assert.Equal("Leave this without saving what you've changed?", Assert.Single(asked));
        stay = false;
        await link.ClickAsync();
        await Expect(page.Locator("#log [name=description]")).ToBeVisibleAsync();
        // Nothing changed here yet, so nothing's asked.
        await page.Locator("dialog.fd-sheet [data-close]").First.ClickAsync();
        Assert.Equal(2, asked.Count);
    }
}
