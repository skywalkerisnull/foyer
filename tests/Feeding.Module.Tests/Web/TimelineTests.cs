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
        Assert.Empty(On(after, "2026-07-02"));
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
        await using var db = new Npgsql.NpgsqlConnection(app.Database);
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
}
