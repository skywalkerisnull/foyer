using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

public class TimelineTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    /// <summary>What a day of the page shows, in order of name.</summary>
    private static string[] On(string html, string day)
    {
        var section = Regex.Match(html, $"<section[^>]*data-day=\"{day}\".*?</section>", RegexOptions.Singleline);
        Assert.True(section.Success, $"{day} isn't in: {html}");
        return [.. Regex.Matches(section.Value, "data-entry=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Order()];
    }

    private static string To(HttpResponseMessage answer)
    {
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        var to = answer.Headers.Location!;
        return to.IsAbsoluteUri ? to.PathAndQuery : to.ToString();
    }

    [Fact]
    public async Task Every_view_shows_the_same_entries_and_keeps_its_address()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // 2 July in Sydney is 14:00Z on the 1st to 14:00Z on the 2nd.
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Time = Rest.At("2026-07-01T23:00Z") });
        var nappy = await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-07-01T14:00Z"), Wet = NappySize.Small });
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.At("2026-07-02T13:59Z") });
        // Into the day, and out of it.
        var before = await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-07-01T09:00Z"), EndTime = Rest.At("2026-07-01T20:00Z") });
        var after = await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-07-02T11:00Z"), EndTime = Rest.At("2026-07-02T19:00Z") });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-02T14:00Z") });
        string[] expected = [.. new[] { $"feed-{feed.Id}", $"nappy-{nappy.Id}", $"dose-{dose.Id}", $"sleep-{before.Id}", $"sleep-{after.Id}" }.Order()];
        foreach (var view in (string[])["list", "ribbon", "lanes"])
        {
            var html = await browser.PageAsync($"/feeding/timeline?day=2026-07-03&view={view}");
            Assert.Equal(expected, On(html, "2026-07-02"));
            Assert.Matches($"<a[^>]*view={view}[^>]*aria-current=\"page\"|aria-current=\"page\"[^>]*view={view}", html);
            // 19:00 to midnight on the 1st: five of its hours.
            Assert.Contains($"sleep-{before.Id}", On(html, "2026-07-01"));
            // Six hours of the first sleep and three of the second.
            Assert.Contains("1 feed, 1 nappy, 9h sleep", Browsing.Words(html));
        }

        // Halfway through nothing: the first of the lanes' and ribbon's blocks starts at the day's start and is six hours long.
        Assert.Matches($"data-entry=\"sleep-{before.Id}\"[^>]*style=\"left:0%;width:25%\"", await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=ribbon"));
    }

    [Fact]
    public async Task An_odd_address_is_still_the_timeline()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        foreach (var query in (string[])["", "?day=2026-13-45", "?view=spiral", "?day=9999-12-31", "?day=0001-01-01", "?kind=9999&done=deleted-x-1"]) await browser.PageAsync("/feeding/timeline" + query);
        foreach (var gone in (string[])["feed/999", "elephant/1", "event/1"]) Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/feeding/timeline/" + gone, Ct)).StatusCode);
    }

    /// <summary>What's too small to press on a day's strip is in its list, one press away.</summary>
    [Fact]
    public async Task A_day_leads_to_its_list_and_the_marks_are_explained_once()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-02T00:00Z") });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-07-01T00:00Z"), Wet = NappySize.Small });
        var ribbon = await browser.PageAsync("/feeding/timeline?day=2026-07-03&view=ribbon&deleted=true");
        var to = Regex.Match(ribbon, "<a href=\"([^\"]+)\">Thu 2 Jul[^<]*<").Groups[1].Value;
        Assert.Equal("/feeding/timeline?day=2026-07-02&view=list&deleted=true", WebUtility.HtmlDecode(to));
        Assert.Contains($"feed-{feed.Id}", On(await browser.PageAsync(WebUtility.HtmlDecode(to)), "2026-07-02"));
        Assert.Contains("Feeds Nappies", Browsing.Words(Assert.Single(Regex.Matches(ribbon, "<p class=\"key\".*?</p>", RegexOptions.Singleline)).Value));
        Assert.DoesNotContain("class=\"key\"", await browser.PageAsync("/feeding/timeline?day=2026-07-03&view=lanes"));
    }

    [Fact]
    public async Task One_kind_alone()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-07-01T23:00Z"), Wet = NappySize.Small });
        Assert.Equal([$"feed-{feed.Id}"], On(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&kind=1"), "2026-07-02"));
    }

    [Fact]
    public async Task Any_mix_of_kinds_over_any_stretch()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        var nappy = await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-07-01T22:00Z"), Wet = NappySize.Small });
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = Rest.At("2026-07-01T21:00Z") });
        var both = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&kind=1&kind=2");
        Assert.Equal([$"feed-{feed.Id}", $"nappy-{nappy.Id}"], On(both, "2026-07-02"));
        Assert.Contains("2 of 9", Browsing.Words(both));
        // What's left out isn't said to be none.
        Assert.Contains("1 feed, 1 nappy", Browsing.Words(both));
        Assert.DoesNotContain("0m sleep", Browsing.Words(both));
        Assert.DoesNotMatch("lane-name\"[^\n]*Sleep", await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=lanes&kind=1&kind=2"));
        Assert.Matches("lane-name\"[^\n]*Sleep", await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=lanes"));
        // The mix is carried to an entry and back, and to other days.
        Assert.Contains($"/feeding/timeline/feed/{feed.Id}?day=2026-07-02&amp;view=list&amp;kind=1&amp;kind=2", both);

        int Shown(string html) => int.Parse(System.Text.RegularExpressions.Regex.Match(html, "data-days=\"(\\d+)\"").Groups[1].Value);
        Assert.Equal(7, Shown(both));
        var month = await browser.PageAsync("/feeding/timeline?day=2026-07-31&view=list&days=30");
        Assert.Equal(30, Shown(month));
        Assert.Equal(3, On(month, "2026-07-02").Count());
        Assert.Contains("day=2026-07-01&amp;days=30", month);
        Assert.Equal(90, Shown(await browser.PageAsync("/feeding/timeline?day=2026-07-31&days=90")));
        // From one day to another; round the wrong way or too long is put right.
        Assert.Equal(3, Shown(await browser.PageAsync("/feeding/timeline?from=2026-07-01&day=2026-07-03")));
        Assert.Equal(3, Shown(await browser.PageAsync("/feeding/timeline?from=2026-07-03&day=2026-07-01")));
        Assert.Equal(90, Shown(await browser.PageAsync("/feeding/timeline?from=2020-07-03&day=2026-07-02")));
        Assert.Equal(7, Shown(await browser.PageAsync("/feeding/timeline?day=2026-07-02&days=12&from=never&kind=77")));
    }

    /// <summary>Days with nothing among days with something aren't drawn. With nothing at all it's said once, and what to do.</summary>
    [Fact]
    public async Task An_empty_view_says_what_to_try()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        const string Said = "Nothing in this view. Try widening the range or clearing the type filter.";
        foreach (var view in (string[])["list", "ribbon", "lanes"])
        {
            foreach (var query in (string[])["day=2026-07-02&kind=2", "day=2026-06-20", "from=2026-07-03&day=2026-07-05"])
            {
                var empty = Browsing.Words(await browser.PageAsync($"/feeding/timeline?{query}&view={view}"));
                Assert.Contains(Said, empty);
                Assert.DoesNotContain("Nothing recorded", empty);
                Assert.DoesNotContain("0m sleep", empty);
            }

            var some = Browsing.Words(await browser.PageAsync($"/feeding/timeline?day=2026-07-02&view={view}"));
            Assert.DoesNotContain(Said, some);
            Assert.DoesNotContain("Nothing recorded", some);
        }
    }

    /// <summary>Which meal it was goes with a meal as with a food, so that what was eaten at once can be told to be one.</summary>
    [Fact]
    public async Task What_was_eaten_says_which_meal_it_was()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, oats) = (await api.FoodAsync("Pear"), await api.FoodAsync("Oats"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", MealOfDay = MealOfDay.Breakfast, FoodIds = { pear.Id }, MealIds = { porridge.Id }, Time = Rest.At("2026-07-01T22:00Z") });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        var entries = (await api.GetAsync<ListTimelineResponse>("timeline?from=2026-07-02&to=2026-07-02&time_zone=Australia/Sydney")).Entries;
        Assert.Equal([(EntryKind.Feed, MealOfDay.Unspecified), (EntryKind.Solids, MealOfDay.Breakfast), (EntryKind.Meal, MealOfDay.Breakfast)], entries.Select(e => (e.Kind, e.MealOfDay)).OrderBy(e => e.Kind));
        var words = Browsing.Words(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list"));
        Assert.Contains("08:00 Breakfast · Pear", words);
        Assert.Contains("08:00 Breakfast · Porridge", words);
    }

    private static string Row(string html, string entry) => Regex.Match(html, $"<div class=\"li[^>]*data-entry=\"{entry}\".*?</div>", RegexOptions.Singleline) is { Success: true } row ? row.Value : throw new Xunit.Sdk.XunitException($"{entry} isn't in: {html}");

    [Fact]
    public async Task Each_event_and_measurement_says_which_kind_it_is()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var at = Rest.At("2026-07-01T23:00Z");
        var events = new List<Event>();
        foreach (var kind in (EventCategory[])[EventCategory.Milestone, EventCategory.Health, EventCategory.Medical, EventCategory.Other]) events.Add(await api.PostAsync<Event>("events", new Event { Title = $"Such as {(int)kind}", Category = kind, Time = at }));
        var measured = new List<(Measurement Of, MeasurementKind Kind, string Icon)>();
        foreach (var (one, kind, icon) in new[]
        {
            (new Measurement { WeightKg = 7.85 }, MeasurementKind.Weight, "scale"), (new Measurement { LengthCm = 67 }, MeasurementKind.Length, "scale"), (new Measurement { HeadCm = 43 }, MeasurementKind.Head, "scale"),
            (new Measurement { TemperatureC = 37.2 }, MeasurementKind.Temperature, "thermometer"), (new Measurement { WeightKg = 7.9, LengthCm = 68 }, MeasurementKind.WeightAndLength, "scale"),
        })
        {
            one.Time = at;
            measured.Add((await api.PostAsync<Measurement>("measurements", one), kind, icon));
        }

        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Time = at });
        var entries = (await api.GetAsync<ListTimelineResponse>("timeline?from=2026-07-02&to=2026-07-02&time_zone=Australia/Sydney")).Entries;
        Assert.All(events, e => Assert.Equal((e.Category, MeasurementKind.Unspecified), entries.Single(x => x.Kind == EntryKind.Event && x.Id == e.Id) is var x ? (x.EventCategory, x.MeasurementKind) : default));
        Assert.All(measured, m => Assert.Equal((EventCategory.Unspecified, m.Kind), entries.Single(x => x.Kind == EntryKind.Measurement && x.Id == m.Of.Id) is var x ? (x.EventCategory, x.MeasurementKind) : default));
        Assert.All(entries, e => Assert.InRange(e.CreateTime.ToDateTime(), DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddSeconds(5)));

        // In the list: its own icon, on its own colour, and in words.
        var list = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list");
        foreach (var (e, icon, colour, name) in events.Zip(["star", "plaster", "syringe", "page"], ["event", "reaction", "solids", "sleep"]).Zip(["Milestone", "Health", "Medical", "Other"], (a, b) => (a.First, a.Second, a.Third, b)))
        {
            var row = Row(list, $"event-{e.Id}");
            Assert.Contains($"href=\"#i-{icon}\"", row);
            Assert.Contains($"<span class=\"tile s\" style=\"--k:var(--k-{colour})\">", row);
            Assert.Contains($"<span class=\"pill\" style=\"--k:var(--k-{colour})\">{name}</span>", row);
        }

        Assert.All(measured, m => Assert.Contains($"href=\"#i-{m.Icon}\"", Row(list, $"measurement-{m.Of.Id}")));
        Assert.Contains(">37.2 °C</span>", WebUtility.HtmlDecode(Row(list, $"measurement-{measured[3].Of.Id}")));
        Assert.Contains("<span class=\"pill\" style=\"--k:var(--k-feed)\">120 mL F</span>", Row(list, $"feed-{feed.Id}"));

        // On a strip a shape of its own, which the ribbon and the lanes explain, and words for whoever can't see it.
        foreach (var view in (string[])["ribbon", "lanes"])
        {
            var html = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=" + view);
            var key = Browsing.Words(Assert.Single(Regex.Matches(html, "<p class=\"key\".*?</p>", RegexOptions.Singleline)).Value);
            foreach (var (e, shape, name) in events.Zip(["milestone", "health", "medical", "other"], ["Milestone", "Health", "Medical", "Other"]))
            {
                Assert.Matches($"class=\"mk k-event is-{shape}[^>]*data-entry=\"event-{e.Id}\"[^>]*title=\"{e.Title}, {name}, 09:00\"", html);
                Assert.Contains(name, key);
            }

            Assert.Matches($"class=\"mk k-measurement is-temperature[^>]*data-entry=\"measurement-{measured[3].Of.Id}\"", html);
            Assert.Contains("Temperature", key);
        }

        // Nothing to explain in lanes that say what they are.
        Assert.DoesNotContain("class=\"key\"", await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=lanes&kind=1"));
    }

    [Fact]
    public async Task Whats_only_just_recorded_stands_out_in_words_too()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // By when it was written down, which is what someone looks for: it may have happened yesterday.
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        async Task AgeAsync(int seconds)
        {
            await using var data = Npgsql.NpgsqlDataSource.Create(app.Tables);
            await using var command = data.CreateCommand($"UPDATE \"FeedingEntries\" SET \"CreatedAt\" = now() - interval '{seconds} seconds'");
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await AgeAsync(2);
        var row = Row(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list"), $"feed-{feed.Id}");
        // As long as is left of its eight seconds, however the page came to be drawn again.
        Assert.Matches("class=\"li fresh\"[^>]*style=\"--age:-[2-6](\\.\\d+)?s\"", row);
        Assert.Contains("Just now", Browsing.Words(row));
        await AgeAsync(9);
        row = Row(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list"), $"feed-{feed.Id}");
        Assert.DoesNotContain("fresh", row);
        Assert.DoesNotContain("Just now", Browsing.Words(row));
        // Nor one that's deleted.
        await AgeAsync(1);
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{feed.Id}");
        Assert.DoesNotContain("Just now", Browsing.Words(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&deleted=true")));
    }

    [Fact]
    public async Task Every_kind_is_ticked_to_begin_with_and_none_is_none()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        int Ticked(string html) => Regex.Count(html, "<input type=\"checkbox\" name=\"kind\"[^>]* checked");
        var all = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list");
        Assert.Equal(9, Ticked(all));
        Assert.DoesNotContain("of 9", Browsing.Words(all));
        // All nine sent is the same as not saying, and so is the form's own mark with them.
        var said = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&filter=open&kind=0" + string.Concat(Enumerable.Range(1, 9).Select(k => $"&kind={k}")));
        Assert.Equal(9, Ticked(said));
        Assert.DoesNotContain("of 9", Browsing.Words(said));
        Assert.Matches("<details[^>]*sift-by[^>]* open", said);
        // The last one unticked: the form's mark is all that's left, and it isn't taken for everything.
        var none = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&kind=0");
        Assert.Equal(0, Ticked(none));
        Assert.Contains("0 of 9", Browsing.Words(none));
        Assert.Contains("No kinds are ticked", Browsing.Words(none));
        Assert.DoesNotContain("data-entry", none);
        Assert.DoesNotContain("Nothing recorded", Browsing.Words(none));
        Assert.Contains("view=lanes&amp;kind=0", none);
        // What's left out isn't said not to be there.
        Assert.DoesNotContain("Nothing recorded", Browsing.Words(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&kind=2")));
    }

    [Fact]
    public async Task Own_dates_and_whats_deleted_are_one_press_away()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        string Link(string html, string words) => WebUtility.HtmlDecode(Regex.Matches(html, "<a[^>]*href=\"([^\"]+)\"[^>]*>.*?</a>", RegexOptions.Singleline).First(m => m.Value.Contains(words, StringComparison.Ordinal)).Groups[1].Value);
        var page = await browser.PageAsync("/feeding/timeline?day=2026-07-31&days=30&kind=1");
        Assert.DoesNotContain("type=\"date\"", page);
        var own = await browser.PageAsync(Link(page, "Dates"));
        // The same days, now to be changed.
        Assert.Matches("name=\"from\"[^>]*value=\"2026-07-02\"", own);
        Assert.Matches("name=\"day\"[^>]*value=\"2026-07-31\"", own);
        Assert.Contains("1 of 9", Browsing.Words(own));
        var deleted = Link(page, "Show what's been deleted".Replace("'", "&#x27;", StringComparison.Ordinal));
        Assert.Contains("deleted=true", deleted);
        Assert.Contains("kind=1", deleted);
        var shown = await browser.PageAsync(deleted);
        Assert.DoesNotContain("deleted=true", Link(shown, "Hide what&#x27;s been deleted"));
        // Kept when a kind is ticked.
        Assert.Contains("<input type=\"hidden\" name=\"deleted\" value=\"true\"", shown);
    }

    [Fact]
    public async Task All_the_days_shown_can_be_asked_about()
    {
        // Offered while it's off, to whoever could turn it on, and nothing is sent by looking.
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, ["--Lumen:LiteLlm:BaseUrl=" + model.Address, "--Lumen:LiteLlm:ApiKey=k", "--Lumen:LiteLlm:DefaultModel=deepseek", "--Lumen:SentTo=Nobody Pty Ltd", "--Home:TimeZone=Australia/Sydney"]);
        var browser = await app.SignInAsync("sam");
        foreach (var (at, about) in (ValueTuple<string, string>[])[("?days=7", "timeline.7d"), ("?days=30", "timeline.30d"), ("?days=90", "timeline.90d"), ("?day=2026-07-03", "timeline.2026-06-27_2026-07-03"), ("?from=2026-07-01&day=2026-07-03", "timeline.2026-07-01_2026-07-03")])
        {
            var page = await browser.PageAsync("/feeding/timeline" + at);
            Assert.Contains($"href=\"/lumen?from=feeding&amp;about={about}", page);
            Assert.Contains("records to Nobody Pty Ltd?", await browser.PageAsync("/lumen?from=feeding&about=" + about));
        }

        foreach (var (at, about) in (ValueTuple<string, string>[])[("today", "today.today"), ("charts/sleep", "chart-sleep.")]) Assert.Contains("about=" + about, await browser.PageAsync("/feeding/" + at));
        Assert.Empty(model.Asked);
    }

    [Fact]
    public async Task Changing_an_entry_changes_only_what_was_changed()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, BreastMinutes = 12, Attachment = "A", Formula = true, FormulaMl = 90, Notes = "Before", Time = Rest.At("2026-07-01T23:00:41Z") });
        var page = $"/feeding/timeline/feed/{feed.Id}?day=2026-07-03&view=lanes";
        using var saved = await browser.SubmitAsync(await browser.PageAsync(page), "log-feed", ("formula_ml", "95"));
        Assert.StartsWith("/feeding/timeline?day=2026-07-03&view=lanes", To(saved));
        var now = await api.GetAsync<Feed>($"feeds/{feed.Id}");
        feed.FormulaMl = 95;
        feed.UpdateTime = now.UpdateTime;
        Assert.Equal(feed, now);

        var nappy = await api.PostAsync<Nappy>("nappies", new Nappy { Dirty = NappySize.Large, Colour = NappyColour.Yellow, Bowels = Bowels.Dry, Time = Rest.At("2026-07-01T23:00Z") });
        using (await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/nappy/{nappy.Id}"), "log-nappy", ("time", "10:15"))) { }
        var changed = await api.GetAsync<Nappy>($"nappies/{nappy.Id}");
        Assert.Equal((NappySize.Large, NappyColour.Yellow, Bowels.Dry, Rest.At("2026-07-02T00:15Z")), (changed.Dirty, changed.Colour, changed.Bowels, changed.Time));
    }

    [Fact]
    public async Task A_sleep_under_way_can_be_changed_without_ending_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        var html = await browser.PageAsync($"/feeding/timeline/sleep/{sleep.Id}");
        using (await browser.SubmitAsync(html, "log-past")) { }
        Assert.Null((await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
        using var half = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/sleep/{sleep.Id}"), "log-past", ("end_time", "10:00"));
        Assert.Matches("id=\"end_time-error\"[^>]*>Enter a date and a time", await half.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_dose_of_a_stopped_medicine_can_still_be_changed()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Old one", IntervalHours = 4 });
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.At("2026-07-01T23:00Z") });
        var html = await browser.PageAsync($"/feeding/timeline/dose/{dose.Id}");
        Assert.Contains("Old one", html);
        using (await browser.SubmitAsync(html, "log-dose", ("notes", "Half"))) { }
        Assert.Equal((medicine.Id, "Half"), ((await api.GetAsync<Dose>($"doses/{dose.Id}")).MedicineId, (await api.GetAsync<Dose>($"doses/{dose.Id}")).Notes));
    }

    [Fact]
    public async Task Deleting_and_undoing_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        using var deleted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}?day=2026-07-02&view=list"), "delete");
        var after = await browser.PageAsync(To(deleted));
        Assert.DoesNotContain("data-entry", after);
        Assert.Contains("Feed deleted", Browsing.Words(after));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"feeds/{feed.Id}"));

        using var undone = await browser.SubmitAsync(after, "undo");
        Assert.Equal([$"feed-{feed.Id}"], On(await browser.PageAsync(To(undone)), "2026-07-02"));
        // Later, from among what's been deleted.
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{feed.Id}");
        var all = await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list&deleted=true");
        Assert.Contains("Deleted", Browsing.Words(all));
        using var restored = await browser.SubmitAsync(all, "undo");
        Assert.Contains("deleted=true", To(restored));
        await api.GetAsync<Feed>($"feeds/{feed.Id}");
    }

    [Fact]
    public async Task Deleting_says_what_goes_with_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        Assert.DoesNotContain("The nappy recorded with it goes too", Browsing.Words(await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}")));
        // Today's app can record both as one.
        await using var db = new Npgsql.NpgsqlConnection(app.Tables);
        await db.OpenAsync(Ct);
        await using var both = new Npgsql.NpgsqlCommand($"UPDATE \"FeedingEntries\" SET \"WetNappies\" = 'S' WHERE \"Id\" = {feed.Id}", db);
        await both.ExecuteNonQueryAsync(Ct);
        Assert.Contains("The nappy recorded with it goes too", Browsing.Words(await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}")));
    }

    [Fact]
    public async Task A_change_made_meanwhile_is_shown_beside_yours()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.At("2026-07-01T23:00Z") });
        var page = await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}");
        feed.FormulaMl = 140;
        await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);

        using var refused = await browser.SubmitAsync(page, "log-feed", ("formula_ml", "95"));
        var html = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("changed while you had it open", Browsing.Words(html));
        Assert.Contains("Formula 140 mL", Browsing.Words(html));
        Assert.Contains("Formula 95 mL", Browsing.Words(html));
        Assert.Equal(140, (await api.GetAsync<Feed>($"feeds/{feed.Id}")).FormulaMl);
        // Having seen it, saving again means it.
        using var meant = await browser.SubmitAsync(html, "log-feed");
        Assert.Equal(HttpStatusCode.Redirect, meant.StatusCode);
        Assert.Equal(95, (await api.GetAsync<Feed>($"feeds/{feed.Id}")).FormulaMl);
    }

    [Fact]
    public async Task One_deleted_meanwhile_says_so_and_keeps_what_was_typed()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.At("2026-07-01T23:00Z") });
        var page = await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}");
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{feed.Id}");
        using var answer = await browser.SubmitAsync(page, "log-feed", ("notes", "Typed"));
        var html = await answer.Content.ReadAsStringAsync(Ct);
        Assert.Contains("deleted while you had it open", Browsing.Words(html));
        Assert.Equal("Typed", Browsing.Form(html, "log-feed").Fields["notes"]);
    }

    [Fact]
    public async Task Saving_twice_is_saved_and_not_a_clash_with_yourself()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.At("2026-07-01T23:00Z") });
        var page = await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}");
        for (var press = 0; press < 2; press++)
        {
            using var saved = await browser.SubmitAsync(page, "log-feed", ("formula_ml", "95"), ("notes", "Sleepy "));
            Assert.Contains("done=saved", To(saved));
        }
    }

    [Fact]
    public async Task Deleting_twice_still_offers_to_undo_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        var page = await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}?day=2026-07-02&view=list");
        using var first = await browser.SubmitAsync(page, "delete");
        using var second = await browser.SubmitAsync(page, "delete");
        Assert.Equal(To(first), To(second));
        using var undone = await browser.SubmitAsync(await browser.PageAsync(To(second)), "undo");
        await api.GetAsync<Feed>($"feeds/{feed.Id}");
    }

    [Fact]
    public async Task Undoing_the_deletion_of_a_sleep_under_way_has_it_under_way_again()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        using var deleted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/sleep/{sleep.Id}"), "delete");
        using var undone = await browser.SubmitAsync(await browser.PageAsync(To(deleted)), "undo");
        Assert.Null((await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
    }

    /// <summary>A night's sleep is as long as it was, whatever the clocks did.</summary>
    [Theory, InlineData("2026-10-03T14:00Z", "2026-10-03T19:00Z", "2026-10-04", "5h"), InlineData("2026-04-04T13:00Z", "2026-04-04T19:00Z", "2026-04-05", "6h"), InlineData("2026-04-04T15:30Z", "2026-04-04T16:10Z", "2026-04-05", "40m")]
    public async Task A_sleep_over_a_change_of_the_clocks(string from, string to, string day, string slept)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At(from), EndTime = Rest.At(to) });
        var page = await browser.PageAsync($"/feeding/timeline?from={day}&day={day}&view=ribbon");
        Assert.Contains($"0 nappies, {slept} sleep", Browsing.Words(page));
        Assert.DoesNotContain("width:-", page);
    }
}
