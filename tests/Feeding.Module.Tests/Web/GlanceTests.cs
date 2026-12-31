using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>The figures beside things, and what stands behind them.</summary>
public class GlanceTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    // Never summer time, so an hour ago is an hour ago on the clock.
    private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static DateTime Today => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Home).Date;
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static Google.Protobuf.WellKnownTypes.Timestamp On(int daysAgo, double hour) =>
        Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(TimeZoneInfo.ConvertTimeToUtc(Today.AddDays(-daysAgo).AddHours(hour), Home));

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Brisbane");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    [Fact]
    public async Task More_says_how_each_thing_stands()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // With nothing recorded it says so, and leads everywhere all the same.
        var empty = Browsing.Words(await browser.PageAsync("/feeding/more"));
        Assert.Contains("Medicines None yet", empty);
        Assert.Contains("Sleep None yet today", empty);
        Assert.Contains("Formula guide Needs a weight", empty);
        Assert.Contains("The baby Age, details and notes", empty);

        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", BirthDate = Day(-140) });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4 });
        var drops = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id });
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1.5) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, Time = Rest.Ago(24 * 40) });
        var egg = await api.FoodAsync("Egg", allergen: true);
        await api.PostAsync<Reaction>("reactions?time_zone=Australia/Brisbane", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = On(3, 9) });
        var words = Browsing.Words(await browser.PageAsync("/feeding/more"));
        foreach (var said in (string[])["Wren 4 months, ", "Medicines 1 being given, of 2", "Vitamin D Given today", "Reactions 1 in the last 30 days", "Formula guide About 105 mL a feed, from a weight 40 days ago",
            "Observations 1 measurement and 1 dose in 90 days", "Events 1 recorded, the last ", "Plan Nothing planned", ", asleep now"]) Assert.Contains(said, words);
        // One that a reaction is recorded to is never said to be due.
        Assert.DoesNotContain(" due", words);
    }

    [Fact]
    public async Task More_is_in_the_order_the_family_knows()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var page = await browser.PageAsync("/feeding/more");
        var main = page[page.IndexOf("id=\"live-more\"", StringComparison.Ordinal)..];
        Assert.Equal(["Monitor", "Tracking", "Measurements", "Settings"], Regex.Matches(main, "<h2>([^<]+)</h2>").Select(m => m.Groups[1].Value));
        Assert.Equal(["/feeding/baby", "/feeding/camera", "/feeding/lumen", "/feeding/events", "/feeding/solids", "/feeding/reactions", "/feeding/solids/plan", "/feeding/foods", "/feeding/medicines", "/feeding/vitamin-d", "/feeding/formula",
            "/feeding/sleep", "/feeding/observations", "/feeding/charts", "/feeding/baby", "/feeding/files", "/settings/apps/feeding"], Regex.Matches(main, "<a class=\"over-row\" href=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
    }

    [Fact]
    public async Task A_medicine_says_what_was_given_and_how_many_are_left()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Notes = "3 mL", Active = true });
        Assert.Contains("No dose recorded yet, 0 of 4 in 24h", Browsing.Words(await browser.PageAsync("/feeding/medicines")));
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, Time = Rest.Ago(1), Notes = "Half" });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, Time = Rest.Ago(30) });
        var page = await browser.PageAsync("/feeding/medicines");
        var words = Browsing.Words(page);
        Assert.Matches("Wait until (tomorrow )?\\d\\d:\\d\\d Last (yesterday )?\\d\\d:\\d\\d, 1 of 4 in 24h, next in (3h|2h 59m)", words);
        Assert.Contains("--of:4;--used:25%", page);
        Assert.Contains("1 being given, of 1", words);
        Assert.Contains("Given lately, 2 in 14 days", words);
        Assert.Contains("Half", words);
        // How long yet is left to the page to count down, and only inside what's asked for again.
        Assert.Matches("class=\"dosed\">[^/]*next in <time datetime=\"[^\"]+Z\" data-until>", page);
        Assert.Contains($"href=\"/feeding/log/dose?medicine={made.Id}", page);
        // What an open page asks for again has all of it, in the one piece that's changed.
        var piece = Regex.Match(await browser.PageAsync("/feeding/medicines/states"), $"<span class=\"may\" data-medicine=\"{made.Id}\".*", RegexOptions.Singleline).Value;
        Assert.Contains("class=\"dosed\"", piece);
        Assert.Contains("next in", piece);
    }

    [Fact]
    public async Task What_was_given_counts_by_name_and_vitamin_d_from_feeds()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var old = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = old.Id, Time = Rest.Ago(50) });
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{old.Id}");
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "vitamin  d", IntervalHours = 20, Active = true });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(26) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(3) });
        var words = Browsing.Words(await browser.PageAsync("/feeding/medicines"));
        Assert.Contains("Given lately, 2 in 14 days", words);
        Assert.Contains("With a feed", words);
    }

    /// <summary>Stop or Start again, whichever the list has for it. Its form is outside the list, which is redrawn.</summary>
    private static Task<HttpResponseMessage> PressAsync(HttpClient browser, string page, int id)
    {
        var button = Regex.Match(page, $"<button[^>]*formaction=\"(/feeding/medicines/{id}/given)\"[^>]*>");
        Assert.True(button.Success, $"No button for {id} in: {page}");
        Assert.Contains(" form=\"given\"", button.Value);
        var (_, fields) = Browsing.Form(page, "given", ("given", Regex.Match(button.Value, " value=\"(\\w+)\"").Groups[1].Value));
        return browser.PostAsync(button.Groups[1].Value, new FormUrlEncodedContent(fields), Ct);
    }

    [Fact]
    public async Task Stopping_one_leaves_the_list_in_its_order_and_is_said()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var first = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Aspirin", IntervalHours = 4, Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Børge's drops", IntervalHours = 4, Active = true });
        var page = await browser.PageAsync("/feeding/medicines");
        // As a page with JavaScript asks: the list sees to itself, and nothing is put above it.
        var (_, fields) = Browsing.Form(page, "given", ("given", "false"));
        using (var said = await browser.PieceAsync(HttpMethod.Post, $"/feeding/medicines/{first.Id}/given", "/feeding/medicines", fields))
        {
            Assert.Equal(HttpStatusCode.OK, said.StatusCode);
            Assert.Contains("Aspirin: no longer given", Assert.Single(said.Headers.GetValues("HX-Trigger")));
        }

        page = await browser.PageAsync("/feeding/medicines");
        Assert.Matches("Aspirin.*No longer given.*drops", Browsing.Words(page));
        Assert.Contains("Start again", page);
    }

    [Fact]
    public async Task One_is_stopped_and_started_without_opening_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Notes = "3 mL", Active = true });
        async Task<Medicine> NowAsync() => await api.GetAsync<Medicine>($"medicines/{made.Id}");
        var page = await browser.PageAsync("/feeding/medicines");
        // Pressed twice, or by two people, it's still stopped.
        for (var press = 0; press < 2; press++)
        {
            using var stopped = await PressAsync(browser, page, made.Id);
            Assert.EndsWith("/feeding/medicines?done=stopped", stopped.Headers.Location!.ToString());
        }

        Assert.Equal((false, 4, 4, 24, "3 mL"), await NowAsync() is var m ? (m.Active, m.IntervalHours, m.MaxDoses, m.PeriodHours, m.Notes) : default);
        page = await browser.PageAsync("/feeding/medicines");
        Assert.DoesNotContain("data-medicine", page);
        using (await PressAsync(browser, page, made.Id)) { }
        Assert.True((await NowAsync()).Active);
        page = await browser.PageAsync("/feeding/medicines");
        await AccessTests.LeaveAsync(app, browser, "feeding.log");
        using var refused = await PressAsync(browser, page, made.Id);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.True((await NowAsync()).Active);
    }

    [Fact]
    public async Task No_form_is_in_a_part_thats_redrawn()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id });
        foreach (var path in (string[])["medicines", "more", "sleep", "vitamin-d", "observations", "today"])
        {
            var page = await browser.PageAsync("/feeding/" + path);
            var parts = Regex.Matches(page, "<(\\w+)[^>]*\\sdata-fresh[^>]*>");
            Assert.NotEmpty(parts);
            foreach (Match part in parts)
            {
                Assert.Contains(" id=\"", part.Value);
                // To where its own tag closes, counting those of the same name inside it.
                var (depth, end) = (0, page.Length);
                foreach (Match tag in Regex.Matches(page[part.Index..], $"<(/?){part.Groups[1].Value}\\b"))
                {
                    depth += tag.Groups[1].Length > 0 ? -1 : 1;
                    if (depth > 0) continue;
                    end = part.Index + tag.Index;
                    break;
                }

                Assert.DoesNotContain("<form", page[part.Index..end]);
            }
        }
    }

    [Fact]
    public async Task Sleep_today_is_at_the_top()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var nap = await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = On(1, 9), EndTime = On(1, 10) });
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        var page = await browser.PageAsync("/feeding/sleep");
        var words = Browsing.Words(page);
        Assert.Matches("Today 1h( 1m)? Asleep now Sleeps today 1 2 sleeps in 30 days On average 1h a day 60 minutes, over 1 day of the last 7", words);
        // Opened from here, it's back here that saving and deleting lead.
        var entry = await browser.PageAsync(Regex.Match(page, $"/feeding/timeline/sleep/{nap.Id}[^\"]*").Value);
        using (var saved = await browser.SubmitAsync(entry, "log-past")) Assert.EndsWith("/feeding/sleep?done=saved", saved.Headers.Location!.ToString());
        using var deleted = await browser.SubmitAsync(entry, "delete");
        Assert.EndsWith($"/feeding/sleep?done=deleted-sleep-{nap.Id}", deleted.Headers.Location!.ToString());
        var after = await browser.PageAsync(deleted.Headers.Location!.ToString());
        Assert.Contains("Sleep deleted", Browsing.Words(after));
        using var undone = await browser.SubmitAsync(after, "undo");
        Assert.EndsWith("/feeding/sleep?done=restored", undone.Headers.Location!.ToString());
        Assert.Equal(2, (await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps.Count);
    }

    [Fact]
    public async Task An_observation_says_what_was_measured_and_keeps_its_place()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { HeadCm = 41, Time = On(5, 9) });
        await api.PostAsync<Measurement>("measurements", new Measurement { LengthCm = 61, Time = On(5, 9) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6.2, LengthCm = 62, HeadCm = 42, Time = On(4, 9) });
        var words = Browsing.Words(await browser.PageAsync("/feeding/observations"));
        foreach (var said in (string[])["Head: 41 cm", "Length: 61 cm", "Weight and length: 6.2 kg, 62 cm, head 42 cm", "3 in the last 90 days"]) Assert.Contains(said, words);
        // What the timeline says of a head size on its own.
        Assert.Contains("head 41 cm", Browsing.Words(await browser.PageAsync($"/feeding/timeline?view=list")));
        var lengths = await browser.PageAsync("/feeding/observations?kind=length");
        Assert.Contains("href=\"/feeding/files?kind=Measurements\"", lengths);
        Assert.InRange(lengths.IndexOf("/feeding/files?kind", StringComparison.Ordinal), 1, lengths.IndexOf("aria-label=\"Kind\"", StringComparison.Ordinal));
        var entry = await browser.PageAsync(Regex.Match(lengths, "/feeding/timeline/measurement/[^\"]*").Value);
        Assert.Contains("href=\"/feeding/observations?kind=length\"", entry);
        // Nowhere but the pages there are.
        entry = await browser.PageAsync(Regex.Match(lengths, "/feeding/timeline/measurement/\\d+").Value + "?back=//evil.example");
        Assert.DoesNotContain("href=\"//evil", entry);
        using var saved = await browser.SubmitAsync(entry, "delete");
        Assert.Matches("^(http://localhost(:\\d+)?)?/feeding/timeline\\?", saved.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Vitamin_d_says_how_it_was_given_and_gives_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.DoesNotContain("log/dose", Browsing.Inside(await browser.PageAsync("/feeding/vitamin-d")));
        var drops = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vit D3 drops", IntervalHours = 1, Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20 });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = On(2, 9) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = On(3, 9) });
        var answer = await api.GetAsync<GetVitaminDResponse>("vitamin-d?time_zone=Australia/Brisbane");
        // Only one that's being given is offered.
        Assert.Equal((1, 1, drops.Id), (answer.FeedsToday, answer.DosesToday, Assert.Single(answer.MedicineIds)));
        var page = await browser.PageAsync("/feeding/vitamin-d");
        var words = Browsing.Words(page);
        Assert.Contains("Given today, 1 time with a feed and 1 time as a medicine", words);
        Assert.Contains("10%", words);
        Assert.Contains($"href=\"/feeding/log/dose?medicine={drops.Id}", page);
    }

    [Fact]
    public async Task What_was_deleted_says_when_and_leads_to_where_it_can_be_restored()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = On(2, 9) });
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{feed.Id}");
        Assert.Matches("Deleted (yesterday )?\\d\\d:\\d\\d, ", Browsing.Words(await browser.PageAsync("/feeding/timeline?view=list&deleted=true")));
        Assert.Matches("class=\"mk k-feed was\" href=\"/feeding/timeline\\?view=list&amp;deleted=true\"", await browser.PageAsync("/feeding/timeline?deleted=true"));
    }

    [Fact]
    public async Task What_was_opened_from_today_goes_back_there()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90 });
        Assert.Contains($"/feeding/timeline/feed/{feed.Id}?back=today", await browser.PageAsync("/feeding/today"));
        using var deleted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}?back=today"), "delete");
        var today = await browser.PageAsync(deleted.Headers.Location!.ToString());
        Assert.Contains("id=\"today\"", today);
        Assert.Contains("Feed deleted", Browsing.Words(today));
        using (await browser.SubmitAsync(today, "undo")) { }
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
    }

    /// <summary>Its rule is beside its name. Its notes and doses are folded away in each, and Add is the first thing there is to press.</summary>
    [Fact]
    public async Task The_medicines_are_a_short_list_with_add_at_the_top()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Notes = "3 mL", Active = true });
        var page = await browser.PageAsync("/feeding/medicines");
        Assert.InRange(page.IndexOf("href=\"/feeding/medicines/new\"", StringComparison.Ordinal), 1, page.IndexOf("id=\"live-medicines\"", StringComparison.Ordinal));
        var folded = Regex.Match(page, $"<details[^>]*id=\"given-{made.Id}\".*?</details>", RegexOptions.Singleline).Value;
        Assert.Contains("Panadol At least 4h apart, at most 4 in 24h", Browsing.Words(page.Replace(folded, "", StringComparison.Ordinal)));
        foreach (var said in (string[])["3 mL", "Not given in 14 days"])
        {
            Assert.Contains(said, Browsing.Words(folded));
            Assert.DoesNotContain(said, Browsing.Words(page.Replace(folded, "", StringComparison.Ordinal)));
        }
    }

    /// <summary>As today's app has a switch on the medicine that's open.</summary>
    [Fact]
    public async Task One_thats_open_is_stopped_in_one_press_too()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var at = $"/feeding/medicines/{made.Id}";
        foreach (var (press, now, done) in ((string, bool, string)[])[("Stop giving it", false, "stopped"), ("Start giving it again", true, "started")])
        {
            var page = await browser.PageAsync(at);
            Assert.Contains(press, Browsing.Words(page));
            using var sent = await browser.PostAsync(at + "/given", new FormUrlEncodedContent(Browsing.Form(page, "given").Fields), Ct);
            Assert.EndsWith("/feeding/medicines?done=" + done, sent.Headers.Location!.ToString());
            Assert.Equal(now, (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Single().Active);
        }

        // Nothing to stop in one not yet added.
        Assert.DoesNotContain("Stop giving it", Browsing.Words(await browser.PageAsync("/feeding/medicines/new")));
    }

    [Fact]
    public async Task Today_says_the_milk_in_one_figure_and_names_the_day()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Time = On(0, 0) });
        await api.PostAsync<Feed>("feeds", new Feed { Ebm = true, EbmMl = 90, Time = On(0, 0) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, BreastMinutes = 12, Time = On(0, 0) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = On(0, 0) });
        var page = await browser.PageAsync("/feeding/today");
        var words = Browsing.Words(page);
        Assert.Contains("210 mL, 12m breast", words);
        Assert.Contains($"So far today {Today:dddd}", words);
        // What each feed was is beside it. How long the last went on isn't known, so nothing is said of it.
        foreach (var said in (string[])["120 mL F", "90 mL EBM", "12m"]) Assert.Contains($"<span class=\"pill\" style=\"--k:var(--k-feed)\">{said}</span>", page);
        Assert.DoesNotContain(">0m</span>", page);
        var latest = page[page.IndexOf(">Recent activity</h2>", StringComparison.Ordinal)..];
        Assert.Matches("<div class=\"li[^>]*>\\s*<small class=\"fig at\">", latest);
    }

    [Fact]
    public async Task Vitamin_d_has_a_week_to_a_row()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var page = await browser.PageAsync("/feeding/vitamin-d");
        var first = DateOnly.ParseExact((await api.GetAsync<GetVitaminDResponse>("vitamin-d?time_zone=Australia/Brisbane")).Days[0].Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        // Monday first, and the first of them under its own weekday.
        Assert.Contains("M T W T F S S", Browsing.Words(page));
        Assert.Matches($"<ol class=\"days\">\\s*<li[^>]*style=\"grid-column-start:{((int)first.DayOfWeek + 6) % 7 + 1}\"", page);
        // With none to give yet, there's the way to add it.
        Assert.Contains("href=\"/feeding/medicines/new\"", page);
    }

    [Fact]
    public async Task Sleep_under_way_is_timed_where_the_sleeps_are()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.DoesNotContain("data-clock", await browser.PageAsync("/feeding/sleep"));
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.6) });
        var page = await browser.PageAsync("/feeding/sleep");
        Assert.Matches("<time[^>]*data-clock>3[67]:\\d\\d</time>", page);
        Assert.Matches("Now awake, end the 3[67]m sleep", Browsing.Words(page));
        Assert.Contains("href=\"/feeding/log/sleep\"", page);
    }

    private static async Task RunAsync(FeedingApp app, string sql)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(app.Tables);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task More_doesnt_wait_for_a_figure_that_wont_come()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await using var data = Npgsql.NpgsqlDataSource.Create(app.Tables);
        await using var holding = await data.OpenConnectionAsync(Ct);
        await using var held = await holding.BeginTransactionAsync(Ct);
        await using (var hold = new Npgsql.NpgsqlCommand("LOCK TABLE \"Events\" IN ACCESS EXCLUSIVE MODE", holding, held)) await hold.ExecuteNonQueryAsync(Ct);
        var asked = System.Diagnostics.Stopwatch.StartNew();
        var words = Browsing.Words(await browser.PageAsync("/feeding/more"));
        Assert.InRange(asked.Elapsed.TotalSeconds, 0, 10);
        Assert.Contains("Events Firsts, falls, illnesses and appointments", words);
        Assert.Contains("Medicines None yet", words);
    }

    [Fact]
    public async Task Every_dose_of_vitamin_d_is_where_the_list_leads()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
        for (var day = 1; day <= 11; day++) await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = On(day, 9) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = On(1, 12) });
        Assert.Contains("href=\"/feeding/observations?kind=medicine\"", await browser.PageAsync("/feeding/medicines"));
        var words = Browsing.Words(await browser.PageAsync("/feeding/observations?kind=medicine"));
        Assert.Contains("11 in the last 90 days", words);
        Assert.Contains("Medicine: Vitamin D, with a feed", words);
        // Among everything they'd be most of it.
        Assert.Contains("0 in the last 90 days", Browsing.Words(await browser.PageAsync("/feeding/observations")));
    }

    [Fact]
    public async Task One_from_todays_app_is_stopped_or_says_why_not()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // Today's app lets two have the same name, and any number of hours.
        await RunAsync(app, """
            INSERT INTO "Medicines" ("Name", "IntervalHours", "SortOrder", "CreatedAt", "IsDeleted")
            VALUES ('Panadol', 4, 1, now(), false), ('panadol', 6, 2, now(), false), ('Odd one', 1000, 3, now(), false);
            INSERT INTO "MedicinesForBabies" ("BabyId", "MedicineId", "Given", "CreatedAt") SELECT 1, "Id", true, "CreatedAt" FROM "Medicines";
            """);
        var all = (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines;
        var page = await browser.PageAsync("/feeding/medicines");
        using (var stopped = await PressAsync(browser, page, all[1].Id)) Assert.EndsWith("?done=stopped", stopped.Headers.Location!.ToString());
        using var odd = await PressAsync(browser, page, all[2].Id);
        Assert.Equal(HttpStatusCode.Redirect, odd.StatusCode);
        Assert.Contains("Not changed", Browsing.Words(await browser.PageAsync(odd.Headers.Location!.ToString())));
        Assert.Equal([true, false, true], (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Select(m => m.Active));
        // Another still can't take a name that's in use.
        all[2].Name = "Panadol";
        all[2].IntervalHours = 4;
        Assert.Contains("name", await api.RefusedAsync(HttpMethod.Put, $"medicines/{all[2].Id}", all[2]));
    }

    [Fact]
    public async Task With_no_medicine_to_give_the_form_leads_to_adding_one()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        Assert.Contains("href=\"/feeding/medicines/new\"", await browser.PageAsync("/feeding/log/dose"));
        await AccessTests.LeaveAsync(app, browser, "feeding.log");
        Assert.DoesNotContain("href=\"/feeding/medicines/new\"", await browser.PageAsync("/feeding/log/dose"));
    }
}
