using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Models.Solids;
using Feeding.Module.Api;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;
using Feeding.Module.Web;
using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Feed = Feeding.Contracts.V1.Feed;
using Meal = Feeding.Contracts.V1.Meal;

namespace Feeding.Module.Tests;

/// <summary>What each of Feeding's settings does, and that until somebody sets one Feeding does what it always has (ADR-0019).</summary>
public class FeedingSettingsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Ways With(Chosen settings) => new(settings, new HttpContextAccessor());

    /// <summary>These are what Feeding had fixed before any of them could be set: one that changes here changes it for a home that never chose.</summary>
    [Theory]
    [InlineData("feeding.nappy_logging", "full")]
    [InlineData("feeding.feeds_logged", "full")]
    [InlineData("feeding.child_colour", "always")]
    [InlineData("feeding.quick_tiles", "feed,nappy,sleep,solids,dose,measurement,event,reaction")]
    [InlineData("feeding.card_button", "feed")]
    [InlineData("feeding.since_feed_colour", "true")]
    [InlineData("feeding.since_feed_amber", "3")]
    [InlineData("feeding.since_feed_red", "4")]
    [InlineData("feeding.still_feeding", "180")]
    [InlineData("feeding.latest_shown", "15")]
    [InlineData("feeding.latest_days", "3")]
    [InlineData("feeding.new_foods_shown", "3")]
    [InlineData("feeding.planned_shown", "3")]
    [InlineData("feeding.expressed_starts", "60")]
    [InlineData("feeding.formula_starts", "110")]
    [InlineData("feeding.amount_step", "10")]
    [InlineData("feeding.time_step", "5")]
    [InlineData("feeding.time_leap", "15")]
    [InlineData("feeding.breakfast_ends", "10:00")]
    [InlineData("feeding.lunch_ends", "14:00")]
    [InlineData("feeding.snack_ends", "17:00")]
    [InlineData("feeding.due_soon", "2")]
    [InlineData("feeding.lately_days", "14")]
    [InlineData("feeding.lately_foods", "12")]
    [InlineData("feeding.picker_opens", "suggested")]
    [InlineData("feeding.foods_view", "cards")]
    [InlineData("feeding.foods_sort", "name")]
    [InlineData("feeding.reaction_foods", "3")]
    [InlineData("feeding.plan_days", "14")]
    [InlineData("feeding.night_starts", "18:00")]
    [InlineData("feeding.night_ends", "06:00")]
    [InlineData("feeding.sleep_days", "30")]
    [InlineData("feeding.timeline_view", "ribbon")]
    [InlineData("feeding.timeline_days", "7")]
    [InlineData("feeding.chart_days", "usual")]
    [InlineData("feeding.vitamin_d_days", "30")]
    [InlineData("feeding.observation_days", "90")]
    [InlineData("feeding.doses_listed", "14")]
    [InlineData("feeding.timeline_longest", "90")]
    [InlineData("feeding.file_size", "26214400")]
    [InlineData("feeding.file_held", "600")]
    [InlineData("feeding.room_every", "15")]
    [InlineData("feeding.room_old", "30")]
    [InlineData("feeding.room_refresh", "60")]
    [InlineData("feeding.sensor_wait", "10")]
    [InlineData("feeding.page_refresh", "30")]
    [InlineData("feeding.ages_refresh", "15")]
    [InlineData("feeding.button_rest", "800")]
    [InlineData("feeding.same_press", "1")]
    [InlineData("feeding.same_record", "5")]
    [InlineData("feeding.camera_stuck", "6")]
    [InlineData("feeding.camera_unwatched", "150")]
    [InlineData("feeding.camera_watching", "10")]
    [InlineData("feeding.camera_wait", "10")]
    [InlineData("feeding.lumen_patterns", "true")]
    [InlineData("feeding.lumen_foods", "true")]
    [InlineData("feeding.lumen_events", "true")]
    [InlineData("feeding.lumen_catalog", "true")]
    [InlineData("feeding.lumen_plan", "true")]
    public void Nobody_having_chosen_its_as_it_was(string id, string usual) => Assert.Equal(usual, FeedingSettings.All.Single(s => s.Id == id).Usual);

    [Fact]
    public void Each_of_them_is_pinned_above() => Assert.Equal(FeedingSettings.All.Select(s => s.Id).Order(),
        typeof(FeedingSettingsTests).GetMethod(nameof(Nobody_having_chosen_its_as_it_was))!.GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>().Select(d => (string)d.Data[0]!).Order());

    /// <summary>What a medicine's rules are, when something has been too long, how warm a room should be and how old a weight may be are for safety, and nobody's to set.</summary>
    [Fact]
    public void Nothing_that_keeps_a_child_safe_is_here()
    {
        Assert.All(FeedingSettings.All, s => Assert.DoesNotMatch("interval|most_doses|limit|over_|overdue|too_warm|band|weight|percentile", s.Id));
        // How long after a feed it's marked is the home's, since it goes by the baby: a cue, and no rule of safety. The colour is a person's to take off, and never the words.
        Assert.Contains("said in words whether or not", FeedingSettings.SinceFeedColour.Description, StringComparison.Ordinal);
        // The only ones that name a medicine, or feeding as such, say what they don't do.
        Assert.Contains("isn't advice", FeedingSettings.ExpressedStarts.Description, StringComparison.Ordinal);
        Assert.Contains("isn't advice", FeedingSettings.FormulaStarts.Description, StringComparison.Ordinal);
        Assert.Contains("doesn't go by this", FeedingSettings.DosesListed.Description, StringComparison.Ordinal);
        // These two can only be made more careful: one keeps a cause in sight, the other keeps one dose from being two.
        Assert.Equal((3, 5, 1), (FeedingSettings.ReactionFoods.Least, FeedingSettings.SameRecord.Least, FeedingSettings.SamePress.Least));
        Assert.Equal((3, 5, 1), (FeedingSettings.ReactionFoods.Of(FeedingSettings.ReactionFoods.Usual), FeedingSettings.SameRecord.Of(FeedingSettings.SameRecord.Usual), FeedingSettings.SamePress.Of(FeedingSettings.SamePress.Usual)));
    }

    [Theory, Setting("feeding.nappy_logging")]
    [InlineData("full", true, false)]
    [InlineData("basic", true, true)]
    [InlineData("none", false, false)]
    public void Nappies_are_logged_in_full_basic_or_not_at_all(string chosen, bool logged, bool basic)
    {
        var ways = With(new Chosen().With(FeedingSettings.NappyLogging, chosen));
        Assert.Equal((logged, basic), (ways.Logs("nappy", 1), ways.Nappies(1) == Ways.Basic));
        // Nothing else goes by it.
        Assert.All(Marks.ToLog.Where(k => k.Kind != "nappy"), k => Assert.True(ways.Logs(k.Kind, 1)));
        Assert.Equal((true, false), (With(new()).Logs("nappy", 1), With(new()).Nappies(1) == Ways.Basic));
    }

    [Theory, Setting("feeding.feeds_logged")]
    [InlineData("full", true, "full", true)]
    [InlineData("basic", true, "basic", true)]
    [InlineData("food", true, "food", false)]
    [InlineData("food", false, "basic", true)]
    public void Feeds_are_logged_in_full_basic_or_with_the_food(string chosen, bool solids, string goesAs, bool button)
    {
        var ways = With(new Chosen().With(FeedingSettings.FeedsLogged, chosen));
        var on = new Used(new Only(solids ? [] : [Switches.Solids]), 1);
        Assert.Equal((goesAs, button), (ways.Feeds(1, solids), ways.Offers("feed", 1, on)));
        Assert.True(ways.Offers("solids", 1, on));
    }

    /// <summary>Everything on but these.</summary>
    private sealed class Only(IReadOnlyList<string> off) : IFeatures
    {
        public bool On(string feature) => !off.Contains(feature);
        public bool On(string feature, string subject) => On(feature);
    }

    [Theory, Setting("feeding.child_colour")]
    [InlineData("always", 1, true), InlineData("always", 3, true)]
    [InlineData("several", 1, false), InlineData("several", 2, true)]
    [InlineData("never", 1, false), InlineData("never", 2, false)]
    public void A_childs_colour_is_shown_always_with_several_or_never(string chosen, int children, bool shown) =>
        Assert.Equal(shown, With(new Chosen().With(FeedingSettings.ChildColour, chosen)).ShowsColour(children));

    [Theory, Setting("feeding.breakfast_ends"), Setting("feeding.lunch_ends"), Setting("feeding.snack_ends")]
    [InlineData("00:00", MealType.Breakfast, MealType.Breakfast)]
    [InlineData("08:59", MealType.Breakfast, MealType.Breakfast)]
    [InlineData("09:00", MealType.Breakfast, MealType.Lunch)]
    [InlineData("10:00", MealType.Lunch, MealType.Lunch)]
    [InlineData("13:00", MealType.Lunch, MealType.Snack)]
    [InlineData("14:00", MealType.Snack, MealType.Snack)]
    [InlineData("17:00", MealType.Dinner, MealType.Snack)]
    [InlineData("18:30", MealType.Dinner, MealType.Dinner)]
    public void Which_meal_it_is_goes_by_the_homes_times(string at, MealType usual, MealType chosen)
    {
        var time = TimeOnly.ParseExact(at, "HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(usual, With(new()).Meals.At(time));
        var theirs = With(new Chosen().With(FeedingSettings.BreakfastEnds, new(9, 0)).With(FeedingSettings.LunchEnds, new(13, 0)).With(FeedingSettings.SnackEnds, new(18, 30)));
        Assert.Equal(chosen, theirs.Meals.At(time));
        // The form's script goes by the same.
        Assert.Equal(("600,840,1020", "540,780,1110"), (With(new()).Meals.Text, theirs.Meals.Text));
    }

    [Theory, Setting("feeding.night_starts"), Setting("feeding.night_ends")]
    [InlineData("17:59", false, false)]
    [InlineData("18:00", true, false)]
    [InlineData("19:30", true, true)]
    [InlineData("00:00", true, true)]
    [InlineData("05:59", true, true)]
    [InlineData("06:00", false, true)]
    [InlineData("07:00", false, false)]
    public void Night_is_from_and_until_when_they_say(string at, bool usual, bool chosen)
    {
        var time = TimeOnly.ParseExact(at, "HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal((usual, chosen), (With(new()).Night(1).Has(time), With(new Chosen().With(FeedingSettings.NightStarts, new(19, 30)).With(FeedingSettings.NightEnds, new(7, 0))).Night(1).Has(time)));
    }

    /// <summary>What each may be keeps them in order, so nothing has to ask what a night within a day, or lunch before breakfast, would mean.</summary>
    [Fact]
    public void Times_that_follow_each_other_always_do()
    {
        Assert.True(FeedingSettings.BreakfastEnds.Most < FeedingSettings.LunchEnds.Least && FeedingSettings.LunchEnds.Most < FeedingSettings.SnackEnds.Least);
        Assert.True(FeedingSettings.NightEnds.Most < FeedingSettings.NightStarts.Least);
    }

    [Fact, Setting("feeding.time_step"), Setting("feeding.time_leap")]
    public void The_times_buttons_move_it_by_what_was_chosen()
    {
        Assert.Equal("5,15", With(new()).Moves);
        Assert.Equal("10,30", With(new Chosen().With(FeedingSettings.TimeStep, 10).With(FeedingSettings.TimeLeap, 30)).Moves);
        // Either way round, and one of each when they're the same.
        Assert.Equal("5,20", With(new Chosen().With(FeedingSettings.TimeStep, 20).With(FeedingSettings.TimeLeap, 5)).Moves);
        Assert.Equal("15", With(new Chosen().With(FeedingSettings.TimeStep, 15)).Moves);
    }

    [Theory, Setting("feeding.due_soon")]
    [InlineData(4, 2, FoodState.Fine)]
    [InlineData(4, 3, FoodState.DueSoon)]
    [InlineData(5, 2, FoodState.DueSoon)]
    [InlineData(6, 0, FoodState.Fine)]
    // Due and overdue are said whatever it is.
    [InlineData(7, 0, FoodState.Due)]
    [InlineData(8, 0, FoodState.Overdue)]
    public void Due_soon_is_as_long_before_as_the_home_says(int daysAgo, int soon, FoodState state)
    {
        var today = new DateOnly(2026, 7, 20);
        Assert.Equal(state.ToString(), $"{Feeding.Services.FoodRules.State(today.AddDays(-daysAgo), 7, today, reacted: false, soon)}");
        Assert.Equal("Reacted", $"{Feeding.Services.FoodRules.State(today.AddDays(-daysAgo), 7, today, reacted: true, soon)}");
    }

    [Fact, Setting("feeding.page_refresh"), Setting("feeding.ages_refresh"), Setting("feeding.button_rest"), Setting("feeding.camera_stuck")]
    public void Scripts_are_told_only_what_isnt_as_usual()
    {
        Assert.Null(With(new()).Waits);
        Assert.Equal("""{"refresh":60000,"rest":1500}""", With(new Chosen().With(FeedingSettings.PageRefresh, TimeSpan.FromSeconds(60)).With(FeedingSettings.ButtonRest, "1500")).Waits);
        Assert.Equal("""{"ages":30000,"stuck":4000}""", With(new Chosen().With(FeedingSettings.AgesRefresh, TimeSpan.FromSeconds(30)).With(FeedingSettings.CameraStuck, TimeSpan.FromSeconds(4))).Waits);
        // What the scripts take for usual is what it is here.
        var assets = new FeedingModule().Assets;
        using var reader = new StreamReader(assets.GetFileInfo("children.js").CreateReadStream());
        Assert.Contains("{ refresh: 30000, ages: 15000, stuck: 6000, rest: 800 }", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact, Setting("feeding.room_old")]
    public void One_missed_reading_isnt_an_old_one()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), With(new()).RoomOld);
        Assert.Equal(TimeSpan.FromMinutes(12), With(new Chosen().With(FeedingSettings.RoomEvery, 5).With(FeedingSettings.RoomOld, 12)).RoomOld);
        Assert.Equal(TimeSpan.FromMinutes(40), With(new Chosen().With(FeedingSettings.RoomEvery, 20).With(FeedingSettings.RoomOld, 12)).RoomOld);
    }

    [Fact, Setting("feeding.same_record")]
    public async Task One_sent_again_is_the_same_for_as_long_as_was_chosen()
    {
        async Task<TimeSpan> KeptAsync(TimeSpan? chosen)
        {
            using var home = CurrentHome.Be(Guid.NewGuid());
            var keeps = new Keeping();
            var dedup = chosen is { } said ? new Feeding.Services.SubmissionDedupService(keeps) { TimeToLive = () => said } : new Feeding.Services.SubmissionDedupService(keeps);
            await dedup.RunIdempotentAsync("dose", Guid.NewGuid(), () => Task.FromResult("one"));
            return keeps.For!.Value;
        }

        Assert.Equal((TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20)), (await KeptAsync(null), await KeptAsync(TimeSpan.FromMinutes(20))));
        await using var app = await FeedingApp.StartAsync(containers, null, "--Feeding:SameRecord=20");
        Assert.Equal(TimeSpan.FromMinutes(20), app.Services.GetRequiredService<Feeding.Services.SubmissionDedupService>().TimeToLive());
    }

    [Fact, Setting("feeding.timeline_longest")]
    public async Task The_timeline_shows_no_more_days_than_was_chosen()
    {
        var today = new DateOnly(2026, 7, 20);
        TimelineAt At(Chosen settings, string query) => TimelineAt.Of(new DefaultHttpContext { Request = { QueryString = new(query) } }.Request.Query, With(settings));
        int Days(Chosen settings, string query) => At(settings, query).Shown(today) is var (first, last) ? last.DayNumber - first.DayNumber + 1 : 0;
        Assert.Equal((90, 7, 90), (Days(new(), "?from=2026-01-01"), Days(new(), ""), Days(new(), "?days=90")));
        var fewer = new Chosen().With(FeedingSettings.TimelineLongest, 60);
        Assert.Equal((60, 30), (Days(fewer, "?from=2026-01-01"), Days(fewer.With(FeedingSettings.TimelineDays, "90"), "?days=90")));
        Assert.Equal([7, 30], At(fewer, "").Offered);
        await using var app = await FeedingApp.StartAsync(containers, null, "--Feeding:TimelineLongest=180");
        using var api = await app.ApiAsync();
        // The page asks for a day more at each end.
        await api.GetAsync<ListTimelineResponse>("timeline?from=2026-01-01&to=2026-07-01&time_zone=UTC");
        Assert.Equal("Ask for 183 days or fewer.", (await api.RefusedAsync(HttpMethod.Get, "timeline?from=2026-01-01&to=2026-07-03&time_zone=UTC"))["to"]);
        Assert.Contains("Up to 180 days", await (await app.SignInAsync("sam")).PageAsync("/feeding/timeline?from=2026-01-01"), StringComparison.Ordinal);
    }

    [Fact, Setting("feeding.latest_shown"), Setting("feeding.latest_days"), Setting("feeding.new_foods_shown"), Setting("feeding.planned_shown")]
    public async Task Todays_lists_are_as_long_as_the_home_chose()
    {
        await using var usual = await FeedingApp.StartAsync(containers);
        using var api = await usual.ApiAsync();
        foreach (var day in (int[])[0, 2, 4]) for (var n = 0; n < 7; n++) await api.PostAsync<Event>("events", new Event { Category = EventCategory.Milestone, Title = $"Day {day} thing {n}", Time = Rest.Ago(day * 24 + 1 + n * 0.1) });
        foreach (var name in (string[])["Pear", "Oats", "Peas", "Plum"])
        {
            var food = await api.FoodAsync(name);
            await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Brisbane", FoodIds = { food.Id }, Time = Rest.Ago(200) });
        }

        await using var chosen = await FeedingApp.StartAsync(containers, usual.Database, "--Feeding:LatestShown=20", "--Feeding:LatestDays=5", "--Feeding:NewFoodsShown=4");
        var (was, now) = (Browsing.Words(await (await usual.SignInAsync("sam")).PageAsync("/feeding/today")), Browsing.Words(await (await chosen.SignInAsync("sam")).PageAsync("/feeding/today")));
        int Things(string page) => Regex.Count(page, @"Day \d thing");
        Assert.Equal((14, 20), (Things(was), Things(now)));
        Assert.Equal((3, 4), (((string[])["Pear", "Oats", "Peas", "Plum"]).Count(f => Lately(was).Contains(f, StringComparison.Ordinal)), ((string[])["Pear", "Oats", "Peas", "Plum"]).Count(f => Lately(now).Contains(f, StringComparison.Ordinal))));

        // With nothing in those days, it says how many. The plan after today: as many as was chosen.
        var pear = (await api.GetAsync<ListFoodsResponse>("foods?time_zone=UTC")).Foods.First(f => f.Name == "Pear").Id;
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        for (var n = 0; n < 5; n++)
            await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{tomorrow.AddDays(n):yyyy-MM-dd}", MealOfDay = MealOfDay.Lunch, Items = { new PlannedItem { FoodId = pear } } });
        await using var five = await FeedingApp.StartAsync(containers, usual.Database, "--Feeding:PlannedShown=5");
        int Planned(string page) => Regex.Count(Between(page, "Next planned</h3>", "New lately</h3>"), "Pear");
        Assert.Equal((3, 5), (Planned(await (await usual.SignInAsync("sam")).PageAsync("/feeding/today")), Planned(await (await five.SignInAsync("sam")).PageAsync("/feeding/today"))));

        static string Lately(string words) => words[words.IndexOf("New lately", StringComparison.Ordinal)..];
    }

    [Fact]
    public async Task With_nothing_lately_it_says_in_how_many_days()
    {
        await using var usual = await FeedingApp.StartAsync(containers);
        await using var one = await FeedingApp.StartAsync(containers, usual.Database, "--Feeding:LatestDays=1");
        Assert.Contains("Nothing in the last 3 days.", await (await usual.SignInAsync("sam")).PageAsync("/feeding/today"), StringComparison.Ordinal);
        Assert.Contains("Nothing in the last 1 day.", await (await one.SignInAsync("sam")).PageAsync("/feeding/today"), StringComparison.Ordinal);
    }

    /// <summary>The time since the last feed, wherever it shows: amber from three hours and red from four, each person's to take the colour off. It's said in words either way.</summary>
    [Theory, Setting("feeding.since_feed_colour")]
    [InlineData(1, null, ""), InlineData(3.5, "amber", "Over 3h"), InlineData(5, "red", "Over 4h")]
    public async Task The_time_since_a_feed_is_coloured_once_its_been_long_and_always_said(double hours, string? band, string words)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, Time = Rest.Ago(hours) });
        var (sam, alex) = (await app.SignInAsync("test-parent"), await app.SignInAsync("alex"));
        string[] places = ["/feeding/today", "/feeding/last-feed", "/"];
        foreach (var place in places)
        {
            var page = await sam.PageAsync(place);
            // Today has it twice: in its tile, and in the line over the page where there's room for one.
            var numbers = Regex.Matches(page, "<span class=\"long\"[^>]*>").Select(m => m.Value).ToList();
            Assert.NotEmpty(numbers);
            Assert.All(numbers, number =>
            {
                Assert.Equal(band, Regex.Match(number, "data-band=\"(\\w+)\"") is { Success: true } said ? said.Groups[1].Value : null);
                Assert.Contains("data-amber=\"3\" data-red=\"4\"", number, StringComparison.Ordinal);
            });
            if (words.Length > 0) Assert.Contains(words, Browsing.Words(page), StringComparison.Ordinal);
            else Assert.DoesNotContain("Over ", Browsing.Words(page), StringComparison.Ordinal);
        }

        await app.SetAsync("feeding.since_feed_colour", "false", own: true);
        foreach (var place in places)
        {
            var page = await sam.PageAsync(place);
            Assert.DoesNotContain("class=\"long\"", page, StringComparison.Ordinal);
            if (words.Length > 0) Assert.Contains(words, Browsing.Words(page), StringComparison.Ordinal);
            // The other's is still theirs.
            Assert.Contains("class=\"long\"", await alex.PageAsync(place), StringComparison.Ordinal);
        }
    }

    /// <summary>How long is long goes by the baby: an older one goes longer between feeds. One pair for the words, the colour and the script, for the home and for each child.</summary>
    [Fact, Setting("feeding.since_feed_amber"), Setting("feeding.since_feed_red")]
    public async Task The_homes_and_each_childs_hours_are_what_is_said_and_coloured()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Formula = true, Time = Rest.Ago(3.5) });
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, Time = Rest.Ago(3.5) });
        await app.SetAsync("feeding.since_feed_red", "8");
        await app.SetAsync("feeding.since_feed_amber", "5");
        await app.SetAsync("feeding.since_feed_amber", "2", child: second);
        await app.SetAsync("feeding.since_feed_red", "3", child: second);

        var sam = await app.SignInAsync("test-parent");
        async Task IsAsync(int child, string? band, string pair, string words)
        {
            foreach (var place in (string[])[$"/feeding/today?baby={child}", $"/feeding/last-feed?baby={child}"])
            {
                var page = await sam.PageAsync(place);
                var number = Regex.Match(page, "<span class=\"long\"[^>]*>").Value;
                Assert.Contains(pair, number, StringComparison.Ordinal);
                Assert.Equal(band, Regex.Match(number, "data-band=\"(\\w+)\"") is { Success: true } said ? said.Groups[1].Value : null);
                var line = Regex.Match(page, "<small class=\"band\"[^>]*data-amber=\"(?:2|5)\"[^>]*>").Value;
                Assert.Contains(pair, line, StringComparison.Ordinal);
                if (words.Length > 0) Assert.Contains(words, Browsing.Words(page), StringComparison.Ordinal);
            }
        }

        await IsAsync(1, null, "data-amber=\"5\" data-red=\"8\"", "");
        await IsAsync(second, "red", "data-amber=\"2\" data-red=\"3\"", "Over 3h");
        // The colour's own setting says the home's hours, and not the usual ones.
        var said = await api.GetStringAsync("/v1/people/me/settings", Ct);
        Assert.Contains("Amber after 5 hours and red after 8 hours", said, StringComparison.Ordinal);
    }

    /// <summary>Red is later than amber, whichever of the two is changed, and for each child.</summary>
    [Fact, Setting("feeding.since_feed_amber"), Setting("feeding.since_feed_red")]
    public async Task Red_no_later_than_amber_is_refused_and_says_why()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await ChildrenTests.SecondAsync(api, "Jay");

        async Task RefusedAsync(string id, string? value, int? child = null)
        {
            var at = $"/v1/settings/feeding.since_feed_{id}";
            Dictionary<string, string> body = [];
            if (value is not null) body["value"] = value;
            if (child is not null) body["subject"] = $"{child}";
            using var answer = value is null
                ? await api.PostAsync(at + ":reset", System.Net.Http.Json.JsonContent.Create(body), Ct)
                : await api.PutAsync(at, System.Net.Http.Json.JsonContent.Create(body), Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.StatusCode == HttpStatusCode.BadRequest && said.Contains("has to be more", StringComparison.Ordinal), $"{id} {value} {child}: {(int)answer.StatusCode} {said}");
        }

        await RefusedAsync("amber", "4");
        await RefusedAsync("red", "3");
        await app.SetAsync("feeding.since_feed_red", "7", child: second);
        await app.SetAsync("feeding.since_feed_amber", "6", child: second);
        // The child's amber is their own, and the home's red isn't theirs.
        await app.SetAsync("feeding.since_feed_red", "5");
        await RefusedAsync("red", "6", second);
        // Back to the home's red would be before their own amber.
        await RefusedAsync("red", null, second);
        // The home's amber, which is nothing to the child who has their own.
        await app.SetAsync("feeding.since_feed_amber", "4");
        // Back to the usual red, 4, would be no later than the home's amber.
        await RefusedAsync("red", null);
        // A child with an amber of their own and no red goes by the home's red.
        await app.SetAsync("feeding.since_feed_amber", "1", child: 1);
        await app.SetAsync("feeding.since_feed_amber", "4", child: 1);
        await app.SetAsync("feeding.since_feed_amber", "2");
        await RefusedAsync("red", "4");
    }

    [Fact, Setting("feeding.quick_tiles"), Setting("feeding.card_button"), Setting("feeding.timeline_view"), Setting("feeding.timeline_days"), Setting("feeding.chart_days"), Setting("feeding.picker_opens"),
        Setting("feeding.foods_view"), Setting("feeding.foods_sort")]
    public async Task What_a_page_opens_as_is_each_persons_own()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.FoodAsync("Pear");
        var (sam, alex) = (await app.SignInAsync("test-parent"), await app.SignInAsync("alex"));
        await app.SetAsync("feeding.quick_tiles", "event,reaction,dose,measurement,solids,sleep,nappy,feed", own: true);
        await app.SetAsync("feeding.card_button", "nappy", own: true);
        await app.SetAsync("feeding.timeline_view", "list", own: true);
        await app.SetAsync("feeding.timeline_days", "30", own: true);
        await app.SetAsync("feeding.chart_days", "90", own: true);
        await app.SetAsync("feeding.picker_opens", "name", own: true);
        await app.SetAsync("feeding.foods_view", "list", own: true);
        await app.SetAsync("feeding.foods_sort", "-last", own: true);

        async Task<(string, string)> BothAsync(string path, Func<string, string> of) => (of(await alex.PageAsync(path)), of(await sam.PageAsync(path)));
        // The first six over each page, and all of them on Today.
        Assert.Equal(("feed nappy sleep solids dose measurement event reaction", "event reaction dose measurement solids sleep nappy feed"), await BothAsync("/feeding/more", page => Logs(Between(page, "class=\"six\"", "</nav>"))));
        Assert.Equal(("feed nappy sleep solids dose measurement event reaction", "event reaction dose measurement solids sleep nappy feed"), await BothAsync("/feeding/today", page => Logs(Between(page, "class=\"quick kinds\"", "</div>"))));
        Assert.Equal(("Log a feed", "Log a nappy"), await BothAsync("/", page => Browsing.Words(Regex.Match(page, "<a class=\"btn\" href=\"/feeding/log/[^\"]*\">.*?</a>", RegexOptions.Singleline).Value).Trim()));
        // Off, there's no button for it.
        await app.TurnAsync(Switches.Nappies, false);
        Assert.DoesNotContain("class=\"btn\" href=\"/feeding/log/", await sam.PageAsync("/"), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Nappies, true);

        static string Chosen(string page, string bar) => string.Join(' ', Regex.Matches(Between(page, bar, "</nav>"), "aria-current=\"page\"[^>]*>([^<]*)").Select(m => m.Groups[1].Value));
        Assert.Equal(("Ribbon", "List"), await BothAsync("/feeding/timeline", page => Chosen(page, "aria-label=\"View\"")));
        Assert.Equal(("7d", "30d"), await BothAsync("/feeding/timeline", page => Chosen(page, "id=\"tl-days\"")));
        // The way to what isn't usual for them says so, or it would lead back to the page they're on.
        var timeline = WebUtility.HtmlDecode(await sam.PageAsync("/feeding/timeline"));
        Assert.Contains("days=7", timeline, StringComparison.Ordinal);
        Assert.Equal("7d", Chosen(await sam.PageAsync("/feeding/timeline?days=7"), "id=\"tl-days\""));
        Assert.Equal("Ribbon", Chosen(await sam.PageAsync("/feeding/timeline?view=ribbon"), "aria-label=\"View\""));

        Assert.Equal(("cards name", "list -last"), (At(new()), At(new Chosen().With(FeedingSettings.FoodsView, "list").With(FeedingSettings.FoodsSort, "-last"))));
        var list = WebUtility.HtmlDecode(await sam.PageAsync("/feeding/foods"));
        Assert.Contains("<table", list, StringComparison.Ordinal);
        Assert.Contains("view=cards", list, StringComparison.Ordinal);
        Assert.DoesNotContain("<table", await alex.PageAsync("/feeding/foods"), StringComparison.Ordinal);
        Assert.DoesNotContain("<table", await sam.PageAsync("/feeding/foods?view=cards"), StringComparison.Ordinal);
        Assert.Equal(("", "name"), await BothAsync("/feeding/log/solids", page => Regex.Match(Between(page, "aria-label=\"Order\"", "</select>"), "<option value=\"([^\"]*)\" selected").Groups[1].Value));

        static string At(Chosen settings) => FoodsAt.Of(new QueryCollection(), With(settings)) is var at ? $"{at.View} {at.Sort}{at.Query()}" : "";
        static string Logs(string part) => string.Join(' ', Regex.Matches(part, "href=\"/feeding/log/([a-z]+)").Select(m => m.Groups[1].Value));
    }

    [Theory]
    [InlineData("intake", null, "7", "90")]
    [InlineData("solids", null, "30", "90")]
    [InlineData("breastfeeding", null, "30", "90")]
    [InlineData("nursery", null, "1", "90")]
    [InlineData("growth", null, "", "")]
    [InlineData("intake", "30", "30", "30")]
    [InlineData("sleep", "nonsense", "7", "90")]
    public void A_chart_opens_on_the_days_they_chose(string chart, string? asked, string usual, string chosen)
    {
        var today = new DateOnly(2026, 7, 20);
        Assert.Equal((usual, chosen), (ChartAt.Of(chart, asked, null, null, today, opens: "usual")!.Range, ChartAt.Of(chart, asked, null, null, today, opens: "90")!.Range));
    }

    [Fact, Setting("feeding.amount_step"), Setting("feeding.lately_days"), Setting("feeding.lately_foods"), Setting("feeding.reaction_foods"), Setting("feeding.sleep_days"), Setting("feeding.observation_days"),
        Setting("feeding.doses_listed"), Setting("feeding.plan_days"), Setting("feeding.vitamin_d_days")]
    public async Task Lists_and_forms_go_by_what_the_home_chose()
    {
        await using var usual = await FeedingApp.StartAsync(containers);
        using var api = await usual.ApiAsync();
        var foods = new List<int>();
        for (var n = 0; n < 6; n++)
        {
            var food = await api.FoodAsync($"Food {n}");
            foods.Add(food.Id);
            await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Brisbane", FoodIds = { food.Id }, Time = Rest.Ago(n == 5 ? 24 * 20 : 24 * 5) });
        }

        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Drops", IntervalHours = 4 });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(24 * 20) });
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(24 * 60), Ebm = true, EbmMl = 70, Notes = "Long ago" });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(24 * 40 + 1), EndTime = Rest.Ago(24 * 40) });
        await using var app = await FeedingApp.StartAsync(containers, usual.Database, "--Feeding:AmountStep=5", "--Feeding:LatelyDays=30", "--Feeding:LatelyFoods=4", "--Feeding:ReactionFoods=6", "--Feeding:SleepDays=60",
            "--Feeding:ObservationDays=30", "--Feeding:DosesListed=30", "--Feeding:PlanDays=21", "--Feeding:VitaminDDays=60");
        var (was, now) = (await usual.SignInAsync("sam"), await app.SignInAsync("sam"));
        async Task<(T, T)> BothAsync<T>(string path, Func<string, T> of) => (of(await was.PageAsync(path)), of(await now.PageAsync(path)));

        Assert.Equal((2, 0), await BothAsync("/feeding/log/feed", page => Regex.Count(page, "data-step=\"10\"")));
        Assert.Equal((0, 2), await BothAsync("/feeding/log/feed", page => Regex.Count(page, "data-step=\"5\"")));
        Assert.Equal((5, 4), await BothAsync("/feeding/log/solids", page => Regex.Count(Between(page, ">Lately</p>", "</div>"), "name=\"food_ids\"")));
        // Those shown by "Lately", wherever they are in the list.
        Assert.Equal((5, 6), await BothAsync("/feeding/log/solids", page => Regex.Count(page, "data-is=\"[^\"]*lately")));
        Assert.Equal((0, 5), await BothAsync("/feeding/log/reaction", page => Regex.Match(page, "Given in the last \\d days</p>") is { Success: true } m ? Regex.Count(Between(page, m.Value, "</div>"), "name=\"food_ids\"") : 0));
        Assert.Contains("Given in the last 6 days", await now.PageAsync("/feeding/log/reaction"), StringComparison.Ordinal);
        // Every food is still there to be chosen.
        Assert.Equal((6, 6), await BothAsync("/feeding/log/reaction", page => Regex.Count(page, "name=\"food_ids\"")));
        Assert.Equal((false, true), await BothAsync("/feeding/sleep", page => Browsing.Inside(page).Contains("?back=sleep", StringComparison.Ordinal)));
        Assert.Contains("No sleeps in the last 30 days.", await was.PageAsync("/feeding/sleep"), StringComparison.Ordinal);
        Assert.Equal((true, false), await BothAsync("/feeding/observations", page => page.Contains("Long ago", StringComparison.Ordinal)));
        Assert.Equal(("Not given in 14 days", "Given lately, 1 in 30 days"), await BothAsync("/feeding/medicines", page => Regex.Match(page, "Not given in \\d+ days|Given lately, \\d+ in \\d+ days").Value));
        Assert.Equal((14, 21), await BothAsync("/feeding/solids/plan", page => Regex.Matches(page, "/feeding/solids/plan/(\\d{4}-\\d\\d-\\d\\d)").Select(m => m.Groups[1].Value).Distinct().Count()));
        Assert.Equal((30, 60), await BothAsync("/feeding/vitamin-d", page => Regex.Count(Between(page, "<ol class=\"days\">", "</ol>"), "<li")));
        // Whether it may be given is worked out from every dose, however few are listed.
        using var theirs = await app.ApiAsync();
        Assert.Equal((await api.GetAsync<Medicine>($"medicines/{medicine.Id}")).Status, (await theirs.GetAsync<Medicine>($"medicines/{medicine.Id}")).Status);
    }

    /// <summary>Vitamin D ticked on a feed is among a medicine's doses, so a short vitamin D page mustn't leave it out there.</summary>
    [Fact]
    public async Task A_shorter_vitamin_d_page_leaves_no_dose_out_of_medicines()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Feeding:VitaminDDays=14", "--Feeding:DosesListed=60", "--Feeding:ObservationDays=30");
        using var api = await app.ApiAsync();
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 24, Active = true });
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(24 * 40), Ebm = true, EbmMl = 70, VitaminD = true });
        var page = await (await app.SignInAsync("sam")).PageAsync("/feeding/medicines");
        Assert.Contains("Given lately, 1 in 60 days", Browsing.Words(Browsing.Inside(page)), StringComparison.Ordinal);
        // Nor does the page it sends them on to have fewer.
        Assert.Equal(60, new Ways(app.Services.GetRequiredService<ISettings>(), new HttpContextAccessor()).ObservationDays);
    }

    [Theory, InlineData(false), InlineData(true)]
    [Setting("feeding.still_feeding"), Setting("feeding.expressed_starts"), Setting("feeding.formula_starts")]
    public async Task One_child_may_differ_from_the_home(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        foreach (var baby in (int[])[1, second])
        {
            await api.PostAsync<Feed>($"feeds?baby_id={baby}", new Feed { Time = Rest.Ago(2), Breast = true });
            // From 18:30 to 20:00.
            await api.PostAsync<Sleep>($"sleeps?baby_id={baby}", new Sleep { StartTime = Rest.At("2026-07-10T18:30Z"), EndTime = Rest.At("2026-07-10T20:00Z") });
        }

        var browser = await app.SignInAsync("sam");
        async Task<(string, string, bool, int)> OfAsync(int baby)
        {
            var form = Browsing.Form(await browser.PageAsync($"/feeding/log/feed?baby={baby}"), "log-feed").Fields;
            var today = await browser.PageAsync($"/feeding/today?baby={baby}");
            var night = Assert.Single((await api.GetAsync<ListDaysResponse>($"charts/days?first=2026-07-10&last=2026-07-10&time_zone=UTC&baby_id={baby}")).Days).NightMinutes;
            return (form["ebm_ml"], form["formula_ml"], today.Contains("Still feeding?", StringComparison.Ordinal), night);
        }

        Assert.Equal((("60", "110", true, 90), ("60", "110", true, 90)), (await OfAsync(1), await OfAsync(second)));
        await app.SetAsync("feeding.expressed_starts", "80", second);
        await app.SetAsync("feeding.formula_starts", "150", second);
        await app.SetAsync("feeding.still_feeding", "60", second);
        await app.SetAsync("feeding.night_starts", "19:00", second);
        Assert.Equal((("60", "110", true, 90), ("80", "150", false, 0)), (await OfAsync(1), await OfAsync(second)));
        var chart = await browser.PageAsync($"/feeding/charts/sleep?range=own&from=2026-07-09&to=2026-07-11&baby={second}");
        Assert.Contains("Night is a sleep begun from 19:00 to before 06:00.", chart, StringComparison.Ordinal);
        Assert.Contains("Night is a sleep begun from 18:00 to before 06:00.", await browser.PageAsync("/feeding/charts/sleep?range=own&from=2026-07-09&to=2026-07-11&baby=1"), StringComparison.Ordinal);

        // The formula guide works out its own amount, whatever the box starts with.
        async Task<FormulaGuide> GuideAsync(int baby) => await api.GetAsync<FormulaGuide>($"formula-guide?time_zone=UTC&weight_kg=5&age_months=3&baby_id={baby}");
        Assert.Equal(await GuideAsync(1), await GuideAsync(second));
    }

    /// <summary>With one child there's nobody to tell them from, so nothing is said of a child: unless what's in force for them isn't the home's, which would then be nowhere to be seen.</summary>
    [Fact]
    public async Task An_only_childs_own_value_is_never_out_of_sight()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        await app.SetAsync("feeding.night_starts", "19:00", second);
        async Task<string> SettingsAsync() => await (await api.GetAsync("/v1/settings", Ct)).Content.ReadAsStringAsync(Ct);
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, "babies/1");
        Assert.Contains("\"19:00\"", await SettingsAsync(), StringComparison.Ordinal);
        await app.SetAsync("feeding.night_starts", "18:00", second);
        Assert.DoesNotContain($"\"subject\":\"{second}\"", (await SettingsAsync()).Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact, Setting("feeding.same_press")]
    public async Task Log_now_pressed_again_is_the_same_food_for_as_long_as_was_chosen()
    {
        async Task<int> TwiceAsync(params string[] settings)
        {
            await using var app = await FeedingApp.StartAsync(containers, null, settings);
            using var api = await app.ApiAsync();
            var pear = await api.FoodAsync("Pear");
            await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "UTC", FoodIds = { pear.Id }, Time = Rest.Ago(3 / 60d) });
            var browser = await app.SignInAsync("sam");
            using var pressed = await browser.SubmitAsync(await browser.PageAsync($"/feeding/foods/{pear.Id}"), "log-now", ("what", $"food-{pear.Id}"));
            Assert.Equal(HttpStatusCode.Redirect, pressed.StatusCode);
            var day = DateTime.UtcNow;
            return (await api.GetAsync<ListServingsResponse>($"servings?first={day.AddDays(-1):yyyy-MM-dd}&last={day.AddDays(1):yyyy-MM-dd}")).Servings.Count;
        }

        Assert.Equal((2, 1), (await TwiceAsync(), await TwiceAsync("--Feeding:SamePress=5")));
    }

    [Fact, Setting("feeding.file_size"), Setting("feeding.file_held")]
    public async Task A_file_is_as_big_and_held_as_long_as_was_chosen()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Feeding:FileSize=1572864", "--Feeding:FileHeld=120");
        var ways = app.Services.GetRequiredService<Ways>();
        Assert.Equal("That file is over 1.5 MB.", ways.FileTooBig);
        Assert.Equal("That file is over 25 MB.", With(new()).FileTooBig);
        using var api = await app.ApiAsync();
        async Task<string> SentAsync(int bytes)
        {
            using var content = new ByteArrayContent(new byte[bytes]) { Headers = { ContentType = new("application/octet-stream") } };
            using var answer = await api.PostAsync("/feeding/v1/files:import?save=false", content, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            return await answer.Content.ReadAsStringAsync(Ct);
        }

        Assert.Contains("That file is over 1.5 MB.", await SentAsync(1572865), StringComparison.Ordinal);
        // As big as it may be, it's read, and is refused for what's in it.
        Assert.DoesNotContain("That file is over", await SentAsync(1572864), StringComparison.Ordinal);
        var keeps = new Keeping();
        using var home = CurrentHome.Be(Guid.NewGuid());
        FileEndpoints.Hold(keeps, new(new System.Security.Claims.ClaimsIdentity([new("sub", "sam")], "test")), [1], ways.Get(FeedingSettings.FileHeld));
        Assert.Equal(TimeSpan.FromMinutes(2), keeps.For);
    }

    [Fact, Setting("feeding.room_every"), Setting("feeding.room_refresh"), Setting("feeding.sensor_wait"), Setting("feeding.camera_wait")]
    public async Task What_the_server_reads_and_waits_for_is_as_whoever_runs_foyer_chose()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:NurseryChannel=1", "--Ecowitt:PollMinutes=5", "--Feeding:RoomRefresh=120", "--Feeding:SensorWait=4", "--Feeding:CameraWait=20");
        // As the server's files had it before it was a setting.
        Assert.Equal(5, app.Services.GetRequiredService<Ways>().Get(FeedingSettings.RoomEvery));
        Assert.Contains("hx-trigger=\"every 120s\"", await (await app.SignInAsync("sam")).PageAsync("/feeding/today"), StringComparison.Ordinal);
        var clients = app.Services.GetRequiredService<IHttpClientFactory>();
        Assert.Equal((4, 20), (clients.CreateClient(nameof(Feeding.Services.Ambient.IEcowittClient)).Timeout.TotalSeconds, clients.CreateClient(CameraEndpoints.Client).Timeout.TotalSeconds));
    }

    [Fact, Setting("feeding.camera_watching"), Setting("feeding.camera_unwatched")]
    public async Task A_picture_is_ended_when_nobody_has_watched_it_for_that_long()
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, "--Camera:Gateway=" + gateway.Address, "--Feeding:CameraWatching=5", "--Feeding:CameraUnwatched=75");
        var browser = await app.SignInAsync("sam");
        for (var n = 0; n < 6; n++) Assert.Equal(n < 5 ? HttpStatusCode.NoContent : HttpStatusCode.NotFound, (await browser.PostAsync($"/feeding/camera/whep/{Guid.NewGuid()}/still", null, Ct)).StatusCode);

        // The round itself, on a clock of its own.
        var clock = new Hands();
        var watchers = new CameraWatchers(app.Services.GetRequiredService<IHttpClientFactory>(), app.Services.GetRequiredService<Ways>(), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<CameraWatchers>.Instance);
        using var home = CurrentHome.Be(Guid.NewGuid());
        watchers.Began("5e55-10", "sam", gateway.Address);
        clock.On(TimeSpan.FromSeconds(70));
        var before = gateway.Asked.Count;
        await watchers.EndAsync(app.Services.GetRequiredService<Ways>().Get(FeedingSettings.CameraUnwatched), Ct);
        Assert.Equal(before, gateway.Asked.Count);
        clock.On(TimeSpan.FromSeconds(10));
        await watchers.EndAsync(app.Services.GetRequiredService<Ways>().Get(FeedingSettings.CameraUnwatched), Ct);
        Assert.Equal(before + 1, gateway.Asked.Count);
    }

    /// <summary>Weeks start when the home's do, in the figures and in what's said of them. A home that hasn't chosen has Mondays, as it had.</summary>
    [Fact]
    public async Task Weeks_of_solids_start_as_the_homes_do()
    {
        await using var usual = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await usual.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        // A Sunday.
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "UTC", FoodIds = { pear.Id }, Time = Rest.At("2026-07-12T10:00Z") });
        await using var sundays = await FeedingApp.StartAsync(containers, usual.Database, "--Home:TimeZone=UTC", "--Home:WeekStarts=Sunday");
        using var other = await sundays.ApiAsync();
        const string asked = "charts/solids?first=2026-07-01&last=2026-07-31";
        Assert.Equal(("2026-07-06", "2026-07-12"), (Assert.Single((await api.GetAsync<ListSolidsWeeksResponse>(asked)).Weeks).Date, Assert.Single((await other.GetAsync<ListSolidsWeeksResponse>(asked)).Weeks).Date));
        const string page = "/feeding/charts/solids?range=own&from=2026-07-01&to=2026-07-31";
        Assert.Contains("in each week, from Monday.", await (await usual.SignInAsync("sam")).PageAsync(page), StringComparison.Ordinal);
        var theirs = await sundays.SignInAsync("sam");
        Assert.Contains("in each week, from Sunday.", await theirs.PageAsync(page), StringComparison.Ordinal);
        Assert.Equal("S M T W T F S", Browsing.Words(Between(await theirs.PageAsync("/feeding/vitamin-d"), "<div class=\"days names\" aria-hidden=\"true\">", "</div>")).Trim());
    }

    private static string Between(string page, string from, string to)
    {
        var at = page.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0, $"No {from} in: {page}");
        return page[(at + from.Length)..page.IndexOf(to, at, StringComparison.Ordinal)];
    }

    /// <summary>Remembers for how long it was last asked to keep something.</summary>
    private sealed class Keeping : IMemoryCache
    {
        private readonly MemoryCache cache = new(new MemoryCacheOptions());
        private ICacheEntry? last;
        public TimeSpan? For => last?.AbsoluteExpirationRelativeToNow;
        public ICacheEntry CreateEntry(object key) => last = cache.CreateEntry(key);
        public void Remove(object key) => cache.Remove(key);
        public bool TryGetValue(object key, out object? value) => cache.TryGetValue(key, out value);
        public void Dispose() => cache.Dispose();
    }

    private sealed class Hands : TimeProvider
    {
        private long at = 1;
        public void On(TimeSpan by) => at += by.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => at;
    }
}
