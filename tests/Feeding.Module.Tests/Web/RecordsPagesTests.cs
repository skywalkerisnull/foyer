using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

public class RecordsPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static async Task<Measurement[]> MeasuredAsync(HttpClient api, string query = "") => [.. (await api.GetAsync<ListMeasurementsResponse>("measurements" + query)).Measurements];

    [Theory]
    [InlineData("7.845", 7.845)]
    [InlineData("7,8", 7.8)]
    [InlineData(" 7.8 kg", 7.8)]
    public async Task A_weight_is_taken_as_its_typed(string typed, double kg)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("weight_kg", typed));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var only = Assert.Single(await MeasuredAsync(api));
        Assert.Equal((kg, false, false, false), (only.WeightKg, only.HasLengthCm, only.HasHeadCm, only.HasTemperatureC));
    }

    [Theory]
    [InlineData("7800", "Use 0.3 to 40 kg")]
    [InlineData("7800 g", "Enter a number")]
    [InlineData("1,234.5", "Enter a number")]
    [InlineData("", "Enter a weight")]
    public async Task One_that_cant_be_right_is_said_beside_its_box(string typed, string words)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var refused = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("weight_kg", typed));
        Assert.Matches($"id=\"weight_kg-error\"[^>]*>{words}", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Empty(await MeasuredAsync(api));
    }

    [Fact]
    public async Task Every_measurement_is_on_the_timeline_and_opens_with_only_its_own_boxes()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var time = Rest.At("2026-07-01T23:00Z");
        var hot = await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 38.6, Time = time });
        var head = await api.PostAsync<Measurement>("measurements", new Measurement { HeadCm = 43.2, Time = time });
        var both = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.845, LengthCm = 67.5, Time = time });
        var words = Browsing.Words(await browser.PageAsync("/feeding/timeline?day=2026-07-02&view=list"));
        foreach (var said in (string[])["38.6 °C", "43.2 cm", "7.845 kg", "67.5 cm"]) Assert.Contains(said, words);

        var page = await browser.PageAsync($"/feeding/timeline/measurement/{hot.Id}?day=2026-07-02&view=list");
        Assert.DoesNotContain("name=\"weight_kg\"", page);
        using (await browser.SubmitAsync(page, "log-measurement", ("temperature_c", "38.2"))) { }
        Assert.Equal((38.2, time), ((await api.GetAsync<Measurement>($"measurements/{hot.Id}")).TemperatureC, (await api.GetAsync<Measurement>($"measurements/{hot.Id}")).Time));
        // The head can be added to one with a length.
        using (await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/measurement/{both.Id}"), "log-measurement", ("head_cm", "43"))) { }
        Assert.Equal((7.845, 67.5, 43), (await api.GetAsync<Measurement>($"measurements/{both.Id}")) is var m ? (m.WeightKg, m.LengthCm, m.HeadCm) : default);

        using var deleted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/measurement/{head.Id}"), "delete");
        var after = await browser.PageAsync(deleted.Headers.Location!.ToString());
        Assert.Contains("Measurement deleted", Browsing.Words(after));
        using (await browser.SubmitAsync(after, "undo")) { }
        await api.GetAsync<Measurement>($"measurements/{head.Id}");
    }

    [Fact]
    public async Task An_event_is_recorded_changed_and_found()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var refused = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/event"), "log-event");
        Assert.Matches("id=\"title-error\"[^>]*>Say what happened", await refused.Content.ReadAsStringAsync(Ct));
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/event"), "log-event", ("title", "First tooth"), ("category", "1"), ("notes", "Lower left\r\nNo fuss"))) { }
        var made = Assert.Single((await api.GetAsync<ListEventsResponse>("events")).Events);
        Assert.Equal(("First tooth", EventCategory.Milestone, "Lower left\nNo fuss"), (made.Title, made.Category, made.Notes));

        var page = await browser.PageAsync($"/feeding/timeline/event/{made.Id}");
        Assert.Contains("Change an event", Browsing.Words(page));
        using (await browser.SubmitAsync(page, "log-event", ("title", "First teeth"))) { }
        var now = await api.GetAsync<Event>($"events/{made.Id}");
        Assert.Equal(("First teeth", "Lower left\nNo fuss"), (now.Title, now.Notes));

        // However long ago, by any of its words, and "%" is only a "%".
        await api.PostAsync<Event>("events", new Event { Title = "Fell off the couch", Category = EventCategory.Health, Time = Rest.At("2024-01-02T03:00Z") });
        async Task<int> FoundAsync(string words) => (await api.GetAsync<ListEventsResponse>("events?query=" + Uri.EscapeDataString(words))).Events.Count;
        Assert.Equal((1, 1, 0), (await FoundAsync("COUCH"), await FoundAsync("no fuss"), await FoundAsync("%")));
    }

    [Fact]
    public async Task Changing_a_note_of_several_lines_keeps_them()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Notes = "One\nTwo" });
        var page = await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}");
        // An input box would drop the line break in any browser.
        Assert.Matches("<textarea[^>]*name=\"notes\"", page);
        using (await browser.SubmitAsync(page, "log-feed", ("breast_minutes", "10"))) { }
        Assert.Equal("One\nTwo", (await api.GetAsync<Feed>($"feeds/{feed.Id}")).Notes);
    }

    [Fact]
    public async Task Someone_elses_figure_stays_when_only_the_notes_were_changed_here()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.8, Time = Rest.At("2026-07-01T23:00Z") });
        var address = $"/feeding/timeline/measurement/{made.Id}?day=2026-07-02";
        var page = await browser.PageAsync(address);
        made.WeightKg = 7.9;
        await api.PutAsync<Measurement>($"measurements/{made.Id}", made);
        using var told = await browser.SubmitAsync(page, "log-measurement", ("notes", "At the clinic"));
        var html = await told.Content.ReadAsStringAsync(Ct);
        Assert.Contains("changed while you had it open", Browsing.Words(html));
        using (await browser.SubmitAsync(html, "log-measurement")) { }
        var now = Assert.Single(await MeasuredAsync(api, "?from=2026-07-01T00:00:00Z&to=2026-07-03T00:00:00Z"));
        Assert.Equal((7.9, "At the clinic"), (now.WeightKg, now.Notes));
    }

    [Fact]
    public async Task A_length_and_head_without_a_weight_says_what_to_do()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        using var refused = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("length_cm", "67"), ("head_cm", "43"));
        Assert.Matches("id=\"head_cm-error\"[^>]*>Add the weight too, or record this on its own", await refused.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Every_event_there_has_ever_been()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        Assert.Contains("No events yet", Browsing.Words(await browser.PageAsync("/feeding/events")));
        var laugh = await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = Rest.At("2024-03-01T21:00Z") });
        await api.PostAsync<Event>("events", new Event { Title = "Bumped head", Category = EventCategory.Health, Notes = "On the cot", Time = Rest.Ago(2) });
        var gone = await api.PostAsync<Event>("events", new Event { Title = "A mistake", Category = EventCategory.Other, Time = Rest.Ago(3) });
        await api.SendAsync<DeleteEventResponse>(HttpMethod.Delete, $"events/{gone.Id}");
        var page = await browser.PageAsync("/feeding/events");
        Assert.Matches("href=\"/feeding/more\"[^>]*aria-current=\"page\"", page);
        Assert.Matches("Bumped head.*On the cot.*First laugh", Browsing.Words(page));
        // Under its day, with its kind in words and in a shape of its own.
        Assert.Contains("<h2>02/03/2024</h2>", page);
        Assert.Matches("First laugh</a>\\s*</span>\\s*<span class=\"pill\"[^>]*>Milestone</span>", page);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, "data-kind=\"(\\d)\"[^>]*><svg[^>]*>(.*?)</svg>", System.Text.RegularExpressions.RegexOptions.Singleline).Select(m => m.Groups[2].Value.Trim()).Distinct().Count());
        Assert.Contains($"/feeding/timeline/event/{laugh.Id}", page);
        Assert.Contains("/feeding/log/event", page);
        Assert.DoesNotContain("A mistake", page);
        var firsts = Browsing.Words(await browser.PageAsync("/feeding/events?category=1"));
        Assert.Contains("First laugh", firsts);
        Assert.DoesNotContain("Bumped head", firsts);
        Assert.Contains("None of this kind", Browsing.Words(await browser.PageAsync("/feeding/events?category=3")));
        Assert.Contains("href=\"/feeding/events\"", await browser.PageAsync("/feeding/more"));
        // The API is asked for them all outright: left out, it's still a week.
        Assert.Single((await api.GetAsync<ListEventsResponse>("events")).Events);
        Assert.Equal(2, (await api.GetAsync<ListEventsResponse>("events?all_time=true")).Events.Count);
    }
}
