using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

public class TodayTests(Containers containers)
{
    private const string Zone = "--Home:TimeZone=Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, Zone);
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    [Fact]
    public async Task A_plain_post_saves_and_goes_to_today()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var form = await browser.PageAsync("/feeding/log/feed");
        using var saved = await browser.SubmitAsync(form, "log-feed", ("breast", null), ("formula", "true"), ("formula_ml", "125"), ("notes", "Hungry <b>"), ("date", "2026-01-10"), ("time", "09:30"));
        Assert.Equal((HttpStatusCode.Redirect, "/feeding/today?done=logged-feed"), (saved.StatusCode, saved.Headers.Location!.IsAbsoluteUri ? saved.Headers.Location.PathAndQuery : saved.Headers.Location.ToString()));
        var feed = Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?from=2026-01-01T00:00:00Z&to=2026-02-01T00:00:00Z")).Feeds);
        // Summer time there, though it's asked in any season.
        Assert.Equal((false, 125, "Hungry <b>", Rest.At("2026-01-09T22:30Z")), (feed.Breast, feed.FormulaMl, feed.Notes, feed.Time));
        // Sent again, as a double press or a reload does: still one.
        using var again = await browser.SubmitAsync(form, "log-feed", ("breast", null), ("formula", "true"), ("formula_ml", "125"));
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?from=2026-01-01T00:00:00Z&to=2026-02-01T00:00:00Z")).Feeds);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
    }

    [Fact]
    public async Task Recent_activity_shows_which_kind_of_event_or_measurement_it_is()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Event>("events", new Event { Title = "First needle", Category = EventCategory.Medical, Time = Rest.Ago(0.2) });
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37.2, Time = Rest.Ago(0.3) });
        var page = await browser.PageAsync("/feeding/today");
        var latest = page[page.IndexOf(">Recent activity</h2>", StringComparison.Ordinal)..];
        Assert.Matches("--k-solids\\)\"><svg[^>]*><use href=\"#i-syringe\".*?First needle.*?<span class=\"pill\" style=\"--k:var\\(--k-solids\\)\">Medical</span>", latest.ReplaceLineEndings(" "));
        Assert.Matches("#i-thermometer\".*?Temperature.*?>37.2 °C</span>", WebUtility.HtmlDecode(latest).ReplaceLineEndings(" "));
    }

    /// <summary>A meal and what was beside it are one row, which opens all of it and comes back here.</summary>
    [Fact]
    public async Task What_was_eaten_at_once_is_one_row_of_recent_activity()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, oats) = (await api.FoodAsync("Pear"), await api.FoodAsync("Oats"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", MealOfDay = MealOfDay.Breakfast, FoodIds = { pear.Id }, MealIds = { porridge.Id }, Time = Rest.Ago(0.5) });
        var page = await browser.PageAsync("/feeding/today");
        var row = System.Text.RegularExpressions.Regex.Match(System.Net.WebUtility.HtmlDecode(page), "<a class=\"over-row\" href=\"(/feeding/solids/sitting/meal-\\d+\\?back=today)\">Breakfast · Porridge, Pear</a>");
        Assert.True(row.Success, page);
        var all = await browser.PageAsync(row.Groups[1].Value);
        using var saved = await browser.SubmitAsync(all, "sitting", ("notes", "Half"));
        Assert.EndsWith("/feeding/today?done=saved", saved.Headers.Location!.ToString());
    }

    /// <summary>As today's app: what's new is the wheat, though it was bread that was given, and in what.</summary>
    [Fact]
    public async Task A_new_food_says_what_it_was_in()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (wheat, egg, pear) = (await api.FoodAsync("Wheat"), await api.FoodAsync("Egg"), await api.FoodAsync("Pear"));
        var bread = await api.FoodAsync("Bread", from: wheat.Id);
        var sandwich = await api.PostAsync<Meal>("meals", new Meal { Name = "Sandwich", Foods = { new MealFood { FoodId = egg.Id }, new MealFood { FoodId = bread.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", MealIds = { sandwich.Id }, Time = Rest.Ago(50) });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", FoodIds = { pear.Id, egg.Id }, Time = Rest.Ago(1) });
        var foods = (await api.GetAsync<ListFoodsResponse>("foods?time_zone=Australia/Sydney")).Foods.ToDictionary(f => f.Name);
        Assert.Equal(("Sandwich", "Sandwich", "Sandwich", ""), (foods["Wheat"].FirstHadVia, foods["Egg"].FirstHadVia, foods["Bread"].FirstHadVia, foods["Pear"].FirstHadVia));
        Assert.Equal(("", foods["Bread"].FirstGiven), (foods["Wheat"].FirstGiven, foods["Wheat"].FirstHad));
        var words = Browsing.Words(await browser.PageAsync("/feeding/today"));
        // The bread isn't a new food: the wheat in it is.
        Assert.Matches("New lately Pear \\S.* Egg via Sandwich .* Wheat via Sandwich ", words);
        Assert.DoesNotMatch("New lately .*Bread.* the plan|Pear via", words);

        // Its own first time, before that, was as itself; of a food made from it, by that food's name.
        var oats = await api.FoodAsync("Oats");
        var biscuit = await api.FoodAsync("Oat biscuit", from: oats.Id);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", FoodIds = { biscuit.Id }, Time = Rest.Ago(2) });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", FoodIds = { wheat.Id }, Time = Rest.Ago(80) });
        foods = (await api.GetAsync<ListFoodsResponse>("foods?time_zone=Australia/Sydney")).Foods.ToDictionary(f => f.Name);
        Assert.Equal(("Oat biscuit", "", ""), (foods["Oats"].FirstHadVia, foods["Oat biscuit"].FirstHadVia, foods["Wheat"].FirstHadVia));
        Assert.Equal(foods["Wheat"].FirstGiven, foods["Wheat"].FirstHad);
    }

    [Fact]
    public async Task Htmx_gets_a_panel_and_is_told_its_saved()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        using var asked = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/feed/panel", "/feeding/today");
        var panel = await asked.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("<html", panel);
        var (_, fields) = Browsing.Form(panel, "log-feed", ("breast", null), ("ebm", "true"), ("ebm_ml", "70"));
        using var saved = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/feed/panel", "/feeding/today", fields);
        // Whatever page it was opened over stays, and brings itself up to date.
        Assert.Equal((HttpStatusCode.OK, "none", ""), (saved.StatusCode, saved.Headers.GetValues("HX-Reswap").Single(), await saved.Content.ReadAsStringAsync(Ct)));
        Assert.StartsWith("""{"feeding:logged":{"said":"Feed recorded""", saved.Headers.GetValues("HX-Trigger").Single());
        Assert.Contains("70 mL", Browsing.Words(await browser.PageAsync("/feeding/today")));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task What_was_typed_is_kept_and_each_mistake_is_named(bool htmx)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        (string, string?)[] typed = [("breast", null), ("formula", "true"), ("formula_ml", "lots"), ("notes", "Keep me"), ("date", "2026-10-04"), ("time", "02:30")];
        HttpResponseMessage answer;
        if (htmx)
        {
            using var asked = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/feed/panel", "/feeding/today");
            answer = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/feed/panel", "/feeding/today", Browsing.Form(await asked.Content.ReadAsStringAsync(Ct), "log-feed", typed).Fields);
            Assert.Equal("#log", answer.Headers.GetValues("HX-Retarget").Single());
        }
        else
        {
            answer = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/feed"), "log-feed", typed);
            Assert.Contains("<html", await answer.Content.ReadAsStringAsync(Ct));
        }

        using var __ = answer;
        var html = await answer.Content.ReadAsStringAsync(Ct);
        var (___, kept) = Browsing.Form(html, "log-feed");
        Assert.Equal(("lots", "Keep me", "2026-10-04", "02:30", false), (kept["formula_ml"], kept["notes"], kept["date"], kept["time"], kept.ContainsKey("breast")));
        Assert.Matches("id=\"formula_ml-error\"[^>]*>Enter a whole number", html);
        Assert.Matches("id=\"time-error\"[^>]*>The clocks went forward past 02:30 that day", html);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds?from=2026-10-01T00:00:00Z&to=2026-11-01T00:00:00Z")).Feeds);
    }

    [Fact]
    public async Task A_mistake_only_the_api_knows_is_named_too()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        using var answer = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/feed"), "log-feed", ("breast", null));
        Assert.Matches("id=\"breast-error\"[^>]*>Choose breast, expressed milk or formula", await answer.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Signed_out_htmx_is_sent_to_sign_in_and_back()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var gone = app.NewBrowser();
        using var answer = await gone.PieceAsync(HttpMethod.Get, "/feeding/log/feed/panel", "/feeding/today");
        Assert.Equal((HttpStatusCode.Unauthorized, "/feeding/today"), (answer.StatusCode, answer.Headers.GetValues("HX-Redirect").Single()));
        Assert.Empty(await answer.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Without_its_token_a_post_is_refused()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var answer = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/feed/panel", "/feeding/today", [new("breast", "true")]);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
    }

    [Fact]
    public async Task A_nappy_is_logged()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // Not dirty: what the form holds about a dirty one is left out.
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/nappy"), "log-nappy", ("wet", "2"))) { }
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/nappy"), "log-nappy", ("dirty", "3"), ("colour", "3"))) { }
        var nappies = (await api.GetAsync<ListNappiesResponse>("nappies")).Nappies;
        Assert.Equal((NappySize.Large, NappyColour.Yellow, Bowels.Wet), (nappies[0].Dirty, nappies[0].Colour, nappies[0].Bowels));
        Assert.Equal((NappySize.Medium, NappyColour.Unspecified, Bowels.Unspecified), (nappies[1].Wet, nappies[1].Colour, nappies[1].Bowels));
    }

    [Fact]
    public async Task A_sleep_is_started_ended_and_recorded_after()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/sleep"), "log-start")) { }
        Assert.Contains("Asleep", Browsing.Words(await browser.PageAsync("/feeding/today")));
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/sleep"), "log-end")) { }
        Assert.Contains("Awake", Browsing.Words(await browser.PageAsync("/feeding/today")));
        // Across midnight, and across the end of summer time: nine hours on the clock, ten asleep.
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/sleep"), "log-past", ("start_date", "2026-04-04"), ("start_time", "21:00"), ("end_date", "2026-04-05"), ("end_time", "06:00"))) { }
        Assert.Equal(600, Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps?from=2026-04-01T00:00:00Z&to=2026-04-10T00:00:00Z")).Sleeps).Minutes);
        using var wrong = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/sleep"), "log-past", ("start_date", "2026-04-04"), ("start_time", "21:00"), ("end_date", "2026-04-04"), ("end_time", "20:00"));
        Assert.Matches("id=\"end_time-error\"[^>]*>It has to end after it started", await wrong.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_dose_says_the_wait_in_words()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        Assert.Contains("May be given now", Browsing.Words(await browser.PageAsync("/feeding/log/dose")));
        using (await browser.SubmitAsync(await browser.PageAsync($"/feeding/log/dose?medicine={medicine.Id}"), "log-dose")) { }
        var dose = Assert.Single((await api.GetAsync<ListDosesResponse>("doses")).Doses);
        var (given, next) = (TimeZoneInfo.ConvertTimeFromUtc(dose.Time.ToDateTime(), Sydney), TimeZoneInfo.ConvertTimeFromUtc(dose.Time.ToDateTime().AddHours(4), Sydney));
        // From eight in the evening the wait runs past midnight.
        var until = (next.Date > given.Date ? "tomorrow " : "") + next.ToString("HH:mm");
        foreach (var page in (string[])["/feeding/log/dose", "/feeding/today"]) Assert.Contains($"Wait until {until}", Browsing.Words(await browser.PageAsync(page)));
    }

    [Fact]
    public async Task Today_shows_the_last_of_each_the_day_so_far_and_the_latest()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var empty = Browsing.Words(await browser.PageAsync("/feeding/today"));
        Assert.Contains("No feeds yet", empty);
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 110, Time = Rest.Ago(0.01) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small });
        var html = await browser.PageAsync("/feeding/today");
        var words = Browsing.Words(html);
        Assert.Matches("Last feed.{0,20}" + TimeZoneInfo.ConvertTimeFromUtc(feed.Time.ToDateTime(), Sydney).ToString("HH:mm") + ", ", words);
        Assert.Contains("110 mL", words);
        Assert.Contains("Wet S", words);
        // Elapsed times tick from the server's clock, not the phone's.
        Assert.Matches("data-now=\"[^\"]+Z\"", html);
        Assert.Matches("<time[^>]*data-since", html);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/feeding/log/elephant", Ct)).StatusCode);
    }

    [Fact]
    public async Task Awake_for_a_sleep_deleted_meanwhile_is_said_in_the_form()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest());
        using var asked = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/sleep/panel", "/feeding/today");
        var (_, fields) = Browsing.Form(await asked.Content.ReadAsStringAsync(Ct), "log-end");
        await api.SendAsync<DeleteSleepResponse>(HttpMethod.Delete, $"sleeps/{sleep.Id}");
        using var answer = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/sleep/panel", "/feeding/today", fields);
        var html = await answer.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.DoesNotContain("<html", html);
        Assert.Contains("deleted while you had it open", Browsing.Words(html));
    }

    /// <summary>Everything today's app has on its main screen, in its order.</summary>
    [Fact]
    public async Task The_main_screen_has_all_there_is_to_know_and_to_do()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var empty = await browser.PageAsync("/feeding/today");
        foreach (var kind in (string[])["feed", "nappy", "sleep", "solids", "dose", "measurement", "event", "reaction"]) Assert.Contains($"href=\"/feeding/log/{kind}\"", empty);

        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 110, Time = Rest.Ago(3.5) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Time = Rest.Ago(7) });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id });
        var egg = await api.FoodAsync("Egg", allergen: true);
        var pear = await api.FoodAsync("Pear");
        await api.FoodAsync("Sesame", allergen: true);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { egg.Id, pear.Id }, MealOfDay = MealOfDay.Lunch, TimeZone = "Australia/Brisbane" });
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{DateTime.UtcNow.AddHours(10).AddDays(1):yyyy-MM-dd}", MealOfDay = MealOfDay.Dinner, Items = { new PlannedItem { FoodId = pear.Id } } });

        var html = await browser.PageAsync("/feeding/today");
        var words = Browsing.Words(html);
        html = Browsing.Inside(html);
        string[] order = ["Last feed", "Last nappy", "Log", "So far today", "Allergens", "Medicines", "Solids", "Recent activity"];
        Assert.Equal(order, order.OrderBy(o => System.Text.RegularExpressions.Regex.Match(html, $">{o}</(h2|span)>") is { Success: true } at ? at.Index : throw new InvalidOperationException(o + " isn't there")));
        // How long it's been, in words as well as a colour.
        Assert.Matches("Last feed.{0,60}Over 3h", words);
        Assert.Matches("Last nappy.{0,60}Over 6h", words);
        Assert.Contains("1 of 2 given", words);
        Assert.Matches("Egg.{0,30}×1", words);
        Assert.Matches("1 of 4 in 24h", words);
        Assert.Matches("Meals 1", words);
        Assert.Matches("Tomorrow, dinner.{0,10}Pear", words);
        Assert.Matches("Lunch · (Egg, Pear|Pear, Egg)", words);
    }
}
