using System.Net;
using System.Text.Json;

namespace Foyer.Tests;

/// <summary>What there is to do for a move and who to tell, in its list and on the calendar.</summary>
public sealed partial class MovingTests
{
    private static async Task<List<JsonElement>> JobsAsync(HttpClient api, string of = "jobs") => [.. (await SendAsync(api, HttpMethod.Get, "/v1/moving/jobs")).GetProperty(of).EnumerateArray()];
    private static string Of(JsonElement of, string field) => of.GetProperty(field).GetString()!;

    private static Task ChooseAsync(HttpClient api, string id, bool on) => SendAsync(api, HttpMethod.Put, "/v1/people/me/settings/" + id, new { value = on ? "true" : "false" });

    [Fact, Setting("home.calendar_moving_jobs")]
    public async Task Jobs_follow_the_day_and_are_on_the_grown_ups_calendar()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var kit = await foyer.ApiAsync("child");
        await SendAsync(alex, HttpMethod.Get, "/v1/time-zone"); // which makes them a person
        await SendAsync(kit, HttpMethod.Get, "/v1/time-zone");
        await SendAsync(alex, HttpMethod.Post, "/v1/moving/jobs", new { name = "Wash the curtains" }, HttpStatusCode.BadRequest);
        Assert.Empty(await JobsAsync(alex, "starters"));

        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", new { town = "Otter Bay, Queensland", latitude = -25, longitude = 152, timeZone = "Australia/Brisbane", day = Day(40) });
        var starters = await JobsAsync(alex, "starters");
        Assert.Equal(Day(26), Of(starters.Single(s => Of(s, "key") == "mail"), "day"));
        // With no Mise there's no freezer that Foyer knows of.
        Assert.DoesNotContain(starters, s => Of(s, "key") == "freezer");
        // Pressed twice, each is there once, and what isn't offered is passed over.
        object some = new { keys = new[] { "mail", "bank", "freezer", "prospera:made-up", "nonsense" } };
        await Task.WhenAll(SendAsync(alex, HttpMethod.Post, "/v1/moving/jobs:start", some), SendAsync(alex, HttpMethod.Post, "/v1/moving/jobs:start", some));
        await SendAsync(alex, HttpMethod.Post, "/v1/moving/jobs:start", some);
        var jobs = await JobsAsync(alex);
        Assert.Equal([("Have the mail sent on", Day(26)), ("Bank", "")], jobs.Select(j => (Of(j, "name"), Of(j, "day"))));
        Assert.DoesNotContain(await JobsAsync(alex, "starters"), s => Of(s, "key") is "mail" or "bank");

        var people = (await SendAsync(alex, HttpMethod.Get, "/v1/people")).GetProperty("people").EnumerateArray().ToDictionary(p => Of(p, "role"), p => Of(p, "id"));
        var own = await SendAsync(alex, HttpMethod.Post, "/v1/moving/jobs", new { name = " Wash the curtains ", day = Day(30), personId = people["HOUSEHOLD_ROLE_ADULT"] });
        Assert.Equal(("Wash the curtains", "MOVING_JOB_KIND_DO"), (Of(own, "name"), Of(own, "kind")));
        foreach (var (body, field) in new (object, string)[]
        {
            (new { name = " " }, "name"), (new { name = new string('a', 121) }, "name"), (new { name = "A", note = new string('a', 301) }, "note"), (new { name = "A", day = "soon" }, "day"), (new { name = "A", day = "1931-01-01" }, "day"),
            (new { name = "A", personId = people["HOUSEHOLD_ROLE_CHILD"] }, "person_id"), (new { name = "A", personId = "nonsense" }, "person_id"),
        })
            Assert.Contains($"\"{field}\"", (await SendAsync(alex, HttpMethod.Post, "/v1/moving/jobs", body, HttpStatusCode.BadRequest)).ToString(), StringComparison.Ordinal);

        // The move a week later takes along only what nobody gave a day. Saving one as it is leaves it following.
        var mail = Of(jobs[0], "id");
        await SendAsync(alex, HttpMethod.Put, "/v1/moving/jobs/" + mail, new { name = "Have the mail sent on", note = "At the post office", day = Day(26) });
        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", new { day = Day(47) });
        Assert.Equal([("Wash the curtains", Day(30)), ("Have the mail sent on", Day(33)), ("Bank", "")], (await JobsAsync(alex)).Select(j => (Of(j, "name"), Of(j, "day"))));

        string calendar = $"/v1/calendar?first_day={Day(20)}&last_day={Day(50)}";
        async Task<string[]> OnAsync(HttpClient api) => [.. (await SendAsync(api, HttpMethod.Get, calendar)).GetProperty("entries").EnumerateArray().Where(e => Of(e, "path").StartsWith("/moving", StringComparison.Ordinal)).Select(e => $"{Of(e, "firstDay")} {Of(e, "title")} {Of(e, "path")}")];
        Assert.Equal([$"{Day(30)} Wash the curtains /moving/jobs", $"{Day(33)} Have the mail sent on /moving/jobs", $"{Day(47)} Moving to Otter Bay /moving"], await OnAsync(alex));
        Assert.Empty(await OnAsync(kit));

        // Each grown-up's own to turn off: the jobs alone, or the move and all.
        var page = await foyer.SignInAsync("alex");
        foreach (var shown in (string[])["home.on_calendar", "home.calendar_moving_jobs"]) Assert.Matches($"name=\"on\" value=\"{shown}\" checked", await page.GetStringAsync("/calendar/shows", Ct));
        await ChooseAsync(alex, "home.calendar_moving_jobs", false);
        Assert.Equal([$"{Day(47)} Moving to Otter Bay /moving"], await OnAsync(alex));
        await ChooseAsync(alex, "home.on_calendar", false);
        Assert.Empty(await OnAsync(alex));
        Assert.NotEmpty(await JobsAsync(alex));
        await ChooseAsync(alex, "home.calendar_moving_jobs", true);
        Assert.Empty(await OnAsync(alex));
        await ChooseAsync(alex, "home.on_calendar", true);
        Assert.Equal(3, (await OnAsync(alex)).Length);
        // A child isn't told there's anything to turn off.
        Assert.DoesNotContain("Moving home", await (await foyer.SignInAsync("child-kit")).GetStringAsync("/calendar/shows", Ct));

        await SendAsync(alex, HttpMethod.Post, $"/v1/moving/jobs/{mail}:finish", new { done = true });
        var done = (await JobsAsync(alex)).Single(j => Of(j, "id") == mail);
        Assert.True(done.GetProperty("done").GetBoolean());
        Assert.NotEqual("", Of(done, "doneBy"));
        await SendAsync(alex, HttpMethod.Post, $"/v1/moving/jobs/{mail}:finish", new { done = false });
        Assert.False((await JobsAsync(alex)).Single(j => Of(j, "id") == mail).GetProperty("done").GetBoolean());

        foreach (var (method, path) in new[] { (HttpMethod.Get, "/v1/moving/jobs"), (HttpMethod.Post, "/v1/moving/jobs"), (HttpMethod.Post, "/v1/moving/jobs:start"), (HttpMethod.Put, "/v1/moving/jobs/" + mail), (HttpMethod.Delete, "/v1/moving/jobs/" + mail), (HttpMethod.Post, $"/v1/moving/jobs/{mail}:finish") })
            await SendAsync(kit, method, path, method == HttpMethod.Get || method == HttpMethod.Delete ? null : new { }, HttpStatusCode.Forbidden);
        await SendAsync(alex, HttpMethod.Delete, "/v1/moving/jobs/" + mail);
        await SendAsync(alex, HttpMethod.Delete, "/v1/moving/jobs/" + mail, expected: HttpStatusCode.NotFound);
        Assert.Contains(await JobsAsync(alex, "starters"), s => Of(s, "key") == "mail");

        // They outlive the day, and go if there's no move after all.
        var (id, to) = await ComingAsync(alex);
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to });
        Assert.Equal(2, (await JobsAsync(alex)).Count);
        Assert.DoesNotContain(await OnAsync(alex), e => e.Contains("Moving to", StringComparison.Ordinal));
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id });
        Assert.Equal(2, (await JobsAsync(alex)).Count);
        await SendAsync(alex, HttpMethod.Delete, "/v1/moving/plan");
        Assert.Equal("0", await AskAsync(foyer, "SELECT count(*) FROM home.moving_jobs"));
    }
}
