using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>What today's app had and this didn't, from the list in docs/feeding.</summary>
public class ParityTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Words(string page) => Browsing.Words(Browsing.Inside(page));

    [Fact]
    public async Task What_was_deleted_can_be_read_with_its_notes_before_its_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Omelette", Foods = { new MealFood { FoodId = egg.Id, Amount = "Half of one" } } });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var eaten = await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "UTC", FoodIds = { egg.Id }, MealIds = { meal.Id }, Notes = "Note of solids" });
        List<(string Kind, string List, string Id, string Note)> all =
        [
            ("feed", "feeds", $"{(await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Notes = "Note of a feed" })).Id}", "Note of a feed"),
            ("nappy", "nappies", $"{(await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Notes = "Note of a nappy" })).Id}", "Note of a nappy"),
            ("sleep", "sleeps", $"{(await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(3), EndTime = Rest.Ago(2) })).Id}", "Slept 1h"),
            ("dose", "doses", $"{(await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Notes = "Note of a dose" })).Id}", "Note of a dose"),
            ("measurement", "measurements", $"{(await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 5.2, Notes = "Note of a weight" })).Id}", "Note of a weight"),
            ("event", "events", $"{(await api.PostAsync<Event>("events", new Event { Title = "Rolled", Category = EventCategory.Milestone, Notes = "Note of an event" })).Id}", "Note of an event"),
            .. eaten.Servings.Select(s => (s.HasMealId ? "meal" : "solids", "servings", s.Id, "Note of solids")),
            ("reaction", "reactions", $"{(await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id }, Notes = "Note of hives" })).Id}", "Note of hives"),
        ];
        Assert.Equal(9, all.Count);
        // Someone who may only look: they could read each of these before it was deleted, and in the list since.
        var (sam, alex) = (await app.SignInAsync("sam"), await app.SignInAsync("alex"));
        await AccessTests.LeaveAsync(app, sam);
        foreach (var (kind, list, id, note) in all)
        {
            var page = $"/feeding/timeline/{kind}/{id.Split('-')[^1]}/deleted?view=list&deleted=true";
            using (var there = await alex.GetAsync(page, Ct)) Assert.Equal(HttpStatusCode.NotFound, there.StatusCode);
            using (await api.DeleteAsync($"/feeding/v1/{list}/{id}", Ct)) { }
            Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"{list}/{id}"));
            Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Get, $"{list}/{id}?show_deleted=true"));

            var read = await alex.PageAsync(page);
            Assert.Contains(note, Words(read), StringComparison.Ordinal);
            var (action, _) = Browsing.Form(read, "undo");
            Assert.Contains($"/feeding/timeline/{kind}/{id.Split('-')[^1]}/restore", action, StringComparison.Ordinal);
            var looks = await sam.PageAsync(page);
            Assert.Contains(note, Words(looks), StringComparison.Ordinal);
            Assert.DoesNotContain("method=\"post\"", looks[looks.IndexOf("id=\"main\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
            Assert.Contains(WebUtility.HtmlEncode($"/feeding/timeline/{kind}/{id.Split('-')[^1]}/deleted?"), await sam.PageAsync("/feeding/timeline?view=list&deleted=true"), StringComparison.Ordinal);
        }

        Assert.Contains("Egg Half of one", Words(await alex.PageAsync($"/feeding/timeline/meal/{all.Single(a => a.Kind == "meal").Id[5..]}/deleted")), StringComparison.Ordinal);
        using var back = await alex.SubmitAsync(await alex.PageAsync($"/feeding/timeline/feed/{all[0].Id}/deleted?view=list&deleted=true"), "undo");
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal("Note of a feed", (await api.GetAsync<Feed>($"feeds/{all[0].Id}")).Notes);
    }

    [Fact]
    public async Task A_deleted_records_notes_are_only_for_who_could_read_that_kind()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var medicine = await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var dose = await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id, Notes = "Quite private" });
        using (await api.DeleteAsync($"/feeding/v1/doses/{dose.Id}?baby_id=1", Ct)) { }
        var browser = await app.SignInAsync("sam");
        var (page, call) = ($"/feeding/timeline/dose/{dose.Id}/deleted", $"/feeding/v1/doses/{dose.Id}?show_deleted=true&baby_id=");
        Assert.Contains("Quite private", await browser.PageAsync(page + "?baby=1"), StringComparison.Ordinal);

        // Not as another child's, nor with medicines off, nor by someone who isn't signed in.
        using (var theirs = await browser.GetAsync($"{page}?baby={second}", Ct)) Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        using (var theirs = await api.GetAsync(call + second, Ct)) Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        using (var stranger = app.NewBrowser()) Assert.DoesNotContain("Quite private", await (await stranger.GetAsync(page + "?baby=1", Ct)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Medicines, false);
        using (var off = await browser.GetAsync(page + "?baby=1", Ct)) Assert.DoesNotContain("Quite private", await off.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using (var off = await api.GetAsync(call + "1", Ct)) Assert.Equal(HttpStatusCode.BadRequest, off.StatusCode);
    }

    [Fact]
    public async Task A_meal_says_when_it_was_first_given_its_kinds_and_whats_an_ingredient()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        int fruit;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            var kind = db.FoodClassifications.Add(new() { Name = "Fruit" }).Entity;
            await db.SaveChangesAsync(Ct);
            fruit = kind.Id;
        }

        var pear = await api.PostAsync<Food>("foods", new Food { Name = "Pear", Tier = FoodTier.Ingredient, KindIds = { fruit } });
        var bread = await api.FoodAsync("Bread");
        var toast = await api.FoodAsync("Toast", from: [bread.Id, pear.Id]);
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pear.Id }, new MealFood { FoodId = toast.Id } } });
        Assert.Equal("", meal.FirstGiven);
        foreach (var hours in (int[])[24 * 9, 24 * 4, 24 * 2]) await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(hours), TimeZone = "UTC", MealIds = { meal.Id } });
        var given = await api.GetAsync<Meal>($"meals/{meal.Id}");
        Assert.Equal(($"{DateTime.UtcNow.AddDays(-9):yyyy-MM-dd}", $"{DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}", 3), (given.FirstGiven, given.LastGiven, given.TimesGiven));

        var browser = await app.SignInAsync("sam");
        var page = Words(await browser.PageAsync($"/feeding/meals/{meal.Id}"));
        Assert.Matches("Given 3 times\\. First .+, last .+\\. .*Kinds: Fruit\\. .*Pear Ingredient .*Toast", page);
        Assert.DoesNotContain("Toast Ingredient", page, StringComparison.Ordinal);
        // A food nobody said how often to give, how many it's made from in the drawing, and its kinds under a meal opened in the list.
        Assert.Contains("No schedule.", Words(await browser.PageAsync($"/feeding/foods/{toast.Id}")), StringComparison.Ordinal);
        var drawn = await browser.PageAsync("/feeding/foods?view=from");
        Assert.Matches("aria-label=\"Toast: [^\"]*made from 2 foods\"", drawn);
        Assert.Matches("<text class=\"from\"[^>]*>2</text>", drawn);
        Assert.Matches("What's in it Pear Fruit Toast Fruit", Words(await browser.PageAsync("/feeding/foods?view=list&type=meal")));
    }

    [Fact]
    public async Task Todays_square_of_an_overdue_food_is_marked_until_its_had()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.PostAsync<Food>("foods", new Food { Name = "Egg", Tier = FoodTier.Ingredient, Allergen = true, EveryDays = 3 });
        await api.FoodAsync("Pear");
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(24 * 6), TimeZone = "UTC", FoodIds = { egg.Id } });
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/solids");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "<td [^>]*data-due[^>]*>"));
        Assert.Matches("<td [^>]*data-due[^>]*data-today", page);
        Assert.Contains("Egg, today: overdue. Log it", Words(page), StringComparison.Ordinal);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "UTC", FoodIds = { egg.Id } });
        Assert.DoesNotMatch("<td [^>]*data-due", await browser.PageAsync("/feeding/solids"));
    }

    [Fact]
    public async Task Each_title_has_a_line_under_it_and_save_says_what_it_saves()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(1) });
        var browser = await app.SignInAsync("sam");
        foreach (var page in (string[])["events", "formula", "vitamin-d", "reactions", "sleep", "solids", "solids/plan", "foods", "files", "charts", "charts/nappies", "charts/nursery", "charts/temperature", "baby"])
            Assert.Matches("<h1>[^<]*</h1>(?s:.{0,900})<p class=\"n under\">[^<]{8,90}</p>", await browser.PageAsync("/feeding/" + page));
        foreach (var (page, save) in (ValueTuple<string, string>[])[("log/feed", "Save feed"), ("log/nappy", "Save nappy"), ("log/dose", "Save dose"), ("log/measurement", "Save measurement"), ("log/event", "Save event"), ("log/solids", "Save solids"),
            ("log/reaction", "Save reaction"), ("medicines/new", "Save medicine"), ("foods/new", "Save food"), ("meals/new", "Save meal")])
        {
            var form = await browser.PageAsync("/feeding/" + page);
            Assert.Matches($"<button class=\"btn p saves\" style=\"--k:var\\(--k-[a-z]+\\)\">{save}</button>", form);
            Assert.Contains("<p class=\"n under\">", form, StringComparison.Ordinal);
        }

        // One already recorded is named above its form, with when it was.
        foreach (var (page, what) in (ValueTuple<string, string>[])[($"timeline/feed/{feed.Id}", "Formula 90 mL"), ($"medicines/{medicine.Id}", "Paracetamol"), ($"foods/{egg.Id}", "Egg")])
        {
            var form = await browser.PageAsync("/feeding/" + page);
            Assert.Contains("Save changes</button>", form, StringComparison.Ordinal);
            Assert.Contains(what, Words(form[..form.IndexOf("Save changes", StringComparison.Ordinal)]), StringComparison.Ordinal);
        }

        Assert.Matches("<div class=\"which\">(?s:.*)<strong>[^<]*90 mL[^<]*</strong>\\s*<small>[^<]*\\d\\d:\\d\\d</small>", await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}"));
    }

    [Fact]
    public async Task Blood_has_a_mark_and_each_day_of_vitamin_d_says_its_date_when_pressed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        Assert.Matches("<label class=\"alarm\"><input type=\"radio\" name=\"colour\"[^>]*/>(?s:.{0,200})Blood<svg class=\"i mark\"", await browser.PageAsync("/feeding/log/nappy"));
        var days = System.Text.RegularExpressions.Regex.Matches(await browser.PageAsync("/feeding/vitamin-d"), "popovertarget=\"(day-[0-9-]+)\"(?s:.{0,700}?)<p class=\"which-day\" id=\"([^\"]+)\" popover>([^<]+)</p>");
        Assert.True(days.Count >= 28, $"{days.Count}");
        Assert.All(days, d => Assert.Equal(d.Groups[1].Value, d.Groups[2].Value));
        Assert.Matches("^[A-Z][a-z]+day \\d+ [A-Z][a-z]+: not given$", days[^1].Groups[3].Value);
    }

    [Fact]
    public async Task What_the_growth_chart_still_needs_is_said_to_be_in_babys_details()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 5 });
        var browser = await app.SignInAsync("sam");
        var page = Words(await browser.PageAsync("/feeding/charts/growth"));
        Assert.Contains("in Baby's details", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Profile", page, StringComparison.Ordinal);
    }
}
