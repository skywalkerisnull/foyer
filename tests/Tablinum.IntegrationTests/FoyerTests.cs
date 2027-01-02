using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Foyer;
using Foyer.Tests;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Upkeep;

namespace Tablinum.IntegrationTests;

/// <summary>How it fits in: Home, Needs a look, search, phones, assistants, and pages.</summary>
public class FoyerTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    [Theory, MemberData(nameof(Both))]
    public async Task Home_needs_a_look_and_search_have_it(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        var thing = await adult.ThingAsync(warranty: House.In(9));
        await adult.JobAsync(thing);
        var filter = (await adult.PostItAsync("consumables", new { name = "Rangehood filter", size = "60 cm" })).Id();
        await adult.JobAsync(thing, "Replace the filter", 14, uses: [new { consumableId = filter, amount = 1 }]);

        Assert.Contains("Clean the filter", await alex.GetStringAsync("/", Ct));
        var look = await alex.GetStringAsync("/attention", Ct);
        Assert.All(["Clean the filter", "warranty ends", "rangehood filter"], s => Assert.Contains(s, look));
        // A child is told of the job, and not of what's an adult's to see to.
        look = await robin.GetStringAsync("/attention", Ct);
        Assert.Contains("Clean the filter", look);
        Assert.DoesNotContain("warranty ends", look);
        Assert.Contains($"/tablinum/things/{thing}", await (await alex.SendFormAsync("/search", "/search", ("_handler", "search"), ("q", "dishw"))).Content.ReadAsStringAsync(Ct));
        Assert.Contains($"/tablinum/things/{thing}", await (await alex.SendFormAsync("/search", "/search", ("_handler", "search"), ("q", "BW-60"))).Content.ReadAsStringAsync(Ct));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Jobs_and_the_end_of_a_warranty_are_on_the_calendar(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var thing = await adult.ThingAsync(warranty: House.In(9));
        await adult.JobAsync(thing);
        await adult.JobAsync(thing, "Replace the filter", 14);
        await adult.JobAsync(thing, "Service it", 90);

        async Task<string[]> SeenAsync(HttpClient who) => [.. (await who.GetFromJsonAsync<System.Text.Json.Nodes.JsonNode>($"/v1/calendar?first_day={House.In(-3)}&last_day={House.In(30)}", Ct))!["entries"]!.AsArray()
            .Where(e => (string)e!["part"]! == "tablinum").Select(e => $"{e!["firstDay"]} {e["title"]}")];
        var jobs = await SeenAsync(child);
        Assert.Contains($"{House.In(14)} Replace the filter", jobs);
        Assert.Contains(jobs, j => j.EndsWith("Clean the filter", StringComparison.Ordinal));
        Assert.DoesNotContain(jobs, j => j.Contains("Service it", StringComparison.Ordinal) || j.Contains("warranty", StringComparison.Ordinal));
        Assert.Contains(await SeenAsync(adult), j => j.StartsWith(House.In(9), StringComparison.Ordinal) && j.EndsWith(": warranty ends", StringComparison.Ordinal));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Pages_and_forms_work_without_javascript(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        // Nothing there yet, and each page says what to do.
        foreach (var page in (string[])["things", "papers", "upkeep", "consumables", "trades"]) (await alex.GetAsync("/tablinum/" + page, Ct)).Is(HttpStatusCode.OK);

        var thing = await adult.ThingAsync("Dish<b>washer</b>");
        var job = await adult.JobAsync(thing);
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 1 })).Id();
        var room = (await adult.PostItAsync($"things/{thing}/rooms", new { names = new[] { "Hallway" }, batteryName = "AA battery", batteryCount = 2 })).All("rooms")[0].Id();
        var trade = (await adult.PostItAsync("trades", new { name = "Pip's Plumbing", phone = "07 5550 0100" })).Id();
        await adult.PaperAsync(thing);
        string[] looked = ["things", $"things/{thing}", "papers", "upkeep", $"upkeep/{job.Id()}", "consumables", "trades", "upkeep/done", "low"];
        string[] changing = [$"rooms/{room}", "things/new", $"things/{thing}/edit", "upkeep/new", $"upkeep/{job.Id()}/edit", "consumables/new", $"consumables/{filter}", "trades/new", $"trades/{trade}"];
        foreach (var page in (string[])[.. looked, .. changing])
        {
            var answer = await alex.GetAsync("/tablinum/" + page, Ct);
            Assert.True(answer.StatusCode == HttpStatusCode.OK, $"{page}: {(int)answer.StatusCode}");
            Assert.DoesNotContain("<b>washer", await answer.Content.ReadAsStringAsync(Ct));
        }

        foreach (var page in looked) (await robin.GetAsync("/tablinum/" + page, Ct)).Is(HttpStatusCode.OK);
        foreach (var page in changing) Assert.StartsWith("/denied", (await robin.GetAsync("/tablinum/" + page, Ct)).Headers.Location!.PathAndQuery);
        foreach (var page in (string[])[$"things/{Guid.NewGuid()}", $"upkeep/{Guid.NewGuid()}", $"trades/{Guid.NewGuid()}", $"consumables/{Guid.NewGuid()}", $"papers/{Guid.NewGuid()}/file"]) (await alex.GetAsync("/tablinum/" + page, Ct)).Is(HttpStatusCode.NotFound);

        // Done with one press, once, and undone.
        var done = await robin.SendFormAsync("/tablinum/upkeep", $"/tablinum/upkeep/{job.Id()}/done", ("round", "0"));
        done.Is(HttpStatusCode.Redirect);
        Assert.Contains("?done=", done.Headers.Location!.OriginalString);
        var after = await robin.GetStringAsync(done.Headers.Location.OriginalString, Ct);
        Assert.Contains("/undo", after);
        Assert.DoesNotContain("already said", after);
        var twice = await alex.SendFormAsync("/tablinum/upkeep/new", $"/tablinum/upkeep/{job.Id()}/done", ("round", "0"));
        Assert.Contains("already said", await alex.GetStringAsync(twice.Headers.Location!.OriginalString, Ct));
        var work = (await adult.GetItAsync("work")).All("work").Single().Id();
        for (var i = 0; i < 2; i++) (await robin.SendFormAsync("/tablinum/upkeep", $"/tablinum/work/{work}/undo", ("job", job.Id()))).Is(HttpStatusCode.Redirect);
        Assert.Equal(House.In(0), (await adult.GetItAsync($"jobs/{job.Id()}")).Say("nextDue"));

        // Without the form's token, or without having ticked the box, nothing goes.
        (await alex.PostAsync($"/tablinum/things/{thing}/delete", new FormUrlEncodedContent([new("sure", "true")]), Ct)).Is(HttpStatusCode.BadRequest);
        await alex.SendFormAsync($"/tablinum/things/{thing}/edit", $"/tablinum/things/{thing}/delete");
        await adult.GetItAsync($"things/{thing}");
        Assert.StartsWith("/denied", (await robin.SendFormAsync("/tablinum/upkeep", $"/tablinum/things/{thing}/delete", ("sure", "true"))).Headers.Location!.PathAndQuery);
        await adult.GetItAsync($"things/{thing}");
        await alex.SendFormAsync($"/tablinum/things/{thing}/edit", $"/tablinum/things/{thing}/delete", ("sure", "true"));
        await adult.GetItAsync($"things/{thing}", 404);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_phone_hears_once_and_only_whose_job_it_is(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await adult.MeAsync();
        var robin = await child.MeAsync();
        var (adults, childs) = (await SignUpAsync(adult), await SignUpAsync(child));
        var thing = await adult.ThingAsync();
        await adult.JobAsync(thing, "Anyone's", 3);
        await adult.JobAsync(thing, "Robin's", 3, robin);
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", size = "20 cm" })).Id();
        await adult.JobAsync(thing, "Change it", 12, uses: [new { consumableId = filter, amount = 1 }]);

        // 5 pm in Brisbane, the day before.
        var due = House.Today.AddDays(3);
        Assert.Equal(0, await RoundAsync(foyer, Reminders.At(due, Reminders.JobDue.Lead!, Brisbane).AddMinutes(-1)));
        var at = Reminders.At(due, Reminders.JobDue.Lead!, Brisbane);
        Assert.Equal(3, await RoundAsync(foyer, at));
        Assert.Equal(0, await RoundAsync(foyer, at.AddMinutes(5)));
        var said = foyer.Pushes.Sent.Select(s => (s.Endpoint, s.Notice.Title)).ToList();
        Assert.Equal(2, said.Count(s => s.Title == "Anyone's: due tomorrow"));
        Assert.Equal([childs], said.Where(s => s.Title.StartsWith("Robin", StringComparison.Ordinal)).Select(s => s.Endpoint));
        Assert.Equal(2, await RoundAsync(foyer, Reminders.At(House.Today.AddDays(12), Reminders.BuyFirst.Lead!, Brisbane)));
        Assert.Contains(foyer.Pushes.Sent, s => s.Endpoint == adults && s.Notice.Title == "Buy 1 × filter, 20 cm");
    }

    [Fact]
    public async Task Whats_run_short_late_is_still_said()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        await adult.MeAsync();
        await SignUpAsync(adult);
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 1 })).Id();
        await adult.JobAsync(await adult.ThingAsync(), "Change it", 3, uses: [new { consumableId = filter, amount = 1 }]);
        // Four days after the moment for it, the last one is used for something else.
        var noon = new DateTimeOffset(House.Today.ToDateTime(new TimeOnly(2, 0)), TimeSpan.Zero);
        Assert.Equal(0, await RoundAsync(foyer, noon));
        await adult.PostItAsync($"consumables/{filter}:count", new { left = 0 });
        Assert.Equal(1, await RoundAsync(foyer, noon));
        Assert.Equal(0, await RoundAsync(foyer, noon.AddHours(1)));
    }

    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    internal static async Task<string> SignUpAsync(HttpClient who)
    {
        var endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N");
        (await who.PostAsJsonAsync("/v1/push-devices", new { endpoint, p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)) }, Ct)).EnsureSuccessStatusCode();
        return endpoint;
    }

    internal sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal static async Task<int> RoundAsync(Arrangement foyer, DateTimeOffset now)
    {
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("tablinum").Services.CreateAsyncScope();
        var given = scope.ServiceProvider;
        return await new ReminderRound(given.GetRequiredService<TablinumDbContext>(), given.GetRequiredService<INotifier>(), new HomeClock(new At(now), given.GetRequiredService<IZones>()), given.GetRequiredService<ISettings>()).RunAsync(Ct);
    }

    [Fact]
    public async Task Everything_an_app_can_do_an_assistant_can_but_files()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        var rpcs = foyer.Front.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("tablinum/v1/", StringComparison.Ordinal)).ToList();
        Assert.All(rpcs, r => Assert.NotNull(r.Metadata.GetMetadata<GrpcMethodMetadata>()));
        var names = rpcs.Select(r => r.Metadata.GetMetadata<GrpcMethodMetadata>()!.Method.Name).ToHashSet();
        var tools = Mcp.HouseGuide.Tools.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)).Where(m => m.IsDefined(typeof(McpServerToolAttribute))).ToList();
        var covered = tools.SelectMany(t => t.GetCustomAttribute<RpcAttribute>()!.Names).ToHashSet();
        Assert.Equal(["AddPaper", "GetPaperFile"], names.Except(covered).Order());
        Assert.Empty(covered.Except(names));
        Assert.All(tools.Where(t => t.GetCustomAttribute<RpcAttribute>()!.Names.Any(m => m.StartsWith("Delete", StringComparison.Ordinal))), t => Assert.True(t.IsDefined(typeof(AsksFirstAttribute)), t.Name));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_assistant_asks_before_it_deletes(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        await adult.MeAsync();
        await using var helper = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(foyer.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await foyer.AssistantAsync("parent"), ownsHttpClient: true), cancellationToken: Ct);
        Assert.StartsWith("Asked.", await CallAsync("ask_for_access", new() { ["part"] = "tablinum", ["change"] = true }));
        // What's about the home is in no list for it until it's let look at the part that has it.
        await adult.PostItAsync("bins", new { name = "Red", lid = "#d5224f", count = 1, schedule = new { weekdays = new { days = new[] { "BIN_WEEKDAY_" + House.Today.AddDays(1).DayOfWeek.ToString().ToUpperInvariant() } } } });
        Assert.DoesNotContain("Bins", await CallAsync("around_the_house", []));
        await AnswerAsync();
        Assert.Contains("Bins collected", await CallAsync("around_the_house", []));
        await CallAsync("bins_are_out", new() { ["day"] = House.In(1) });
        Assert.Contains("\"out\":true", (await CallAsync("list_bin_days", [])).Replace(" ", ""));

        await CallAsync("add_thing", new() { ["name"] = "Smoke alarms", ["place"] = "Hall" });
        var thing = (await adult.GetItAsync("things")).All("things").Single().Id();
        var added = await CallAsync("add_upkeep_job", new() { ["thingId"] = thing, ["name"] = "Test them", ["repeats"] = "Months", ["repeatCount"] = 1, ["nextDue"] = House.In(0) });
        Assert.Contains("Test them", added);
        var job = (await adult.GetItAsync("jobs")).All("jobs").Single();
        Assert.Contains("Test them", await CallAsync("house_overview", []));
        await CallAsync("finish_upkeep_job", new() { ["jobId"] = job.Id(), ["round"] = "0" });
        Assert.Equal(House.In(0), (await adult.GetItAsync($"jobs/{job.Id()}")).Say("lastDone"));

        // Asked again after no answer came, or from an old list: nothing twice, and nothing undone.
        var filter = (await adult.PostItAsync("consumables", new { name = "Battery", left = 1 })).Id();
        var (bought, repair) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        for (var n = 0; n < 2; n++)
        {
            await CallAsync("count_consumable", new() { ["consumableId"] = filter, ["bought"] = 4, ["purchaseId"] = bought });
            await CallAsync("record_house_work", new() { ["thingId"] = thing, ["what"] = "New bracket", ["id"] = repair });
        }

        Assert.Equal("5", (await adult.GetItAsync("consumables")).All("consumables").Single().Say("left"));
        Assert.Single((await adult.GetItAsync("work")).All("work"), w => w.Say("what") == "New bracket");
        Assert.Contains("Someone changed this", await CallAsync("update_upkeep_job", new() { ["jobId"] = job.Id(), ["revision"] = job.Say("revision"), ["nextDue"] = House.In(0) }));
        Assert.NotEqual(House.In(0), (await adult.GetItAsync($"jobs/{job.Id()}")).Say("nextDue"));
        await CallAsync("update_upkeep_job", new() { ["jobId"] = job.Id(), ["revision"] = (await adult.GetItAsync($"jobs/{job.Id()}")).Say("revision"), ["name"] = "Test each one" });
        Assert.Equal("Test each one", (await adult.GetItAsync($"jobs/{job.Id()}")).Say("name"));

        var held = System.Text.RegularExpressions.Regex.Match(await CallAsync("delete_thing", new() { ["thingId"] = thing }), "callId \"([^\"]+)\"").Groups[1].Value;
        await adult.GetItAsync($"things/{thing}");
        var ask = (await adult.GetFromJsonAsync<JsonElement>("/v1/assistant-asks", Ct)).ToString();
        Assert.Contains("Smoke alarms", ask);
        await AnswerAsync();
        await CallAsync("check_on_call", new() { ["callId"] = held });
        await adult.GetItAsync($"things/{thing}", 404);

        async Task<string> CallAsync(string tool, Dictionary<string, object?> with) => string.Concat((await helper.CallToolAsync(tool, with, cancellationToken: Ct)).Content.OfType<TextContentBlock>().Select(c => c.Text));
        async Task AnswerAsync()
        {
            var id = (await adult.GetFromJsonAsync<JsonElement>("/v1/assistant-asks", Ct)).GetProperty("asks").EnumerateArray().Last().Id();
            (await adult.PostAsJsonAsync($"/v1/assistant-asks/{id}:answer", new { yes = true, lookOnly = false, hours = 1 }, Ct)).EnsureSuccessStatusCode();
        }
    }
}
