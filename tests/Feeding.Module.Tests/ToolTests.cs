using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Foyer;
using Google.Protobuf.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Feeding.Module.Tests;

/// <summary>Feeding for assistants, through Foyer's /mcp and the SDK's own client.</summary>
public class ToolTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Helper(FeedingApp app, McpClient client) : IAsyncDisposable
    {
        public McpClient Client => client;

        public async Task<(bool Failed, string Text)> TryAsync(string tool, object? arguments = null)
        {
            var values = arguments as IReadOnlyDictionary<string, object?> ?? arguments?.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(arguments));
            var result = await client.CallToolAsync(tool, values, cancellationToken: Ct);
            return (result.IsError == true, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        }

        public async Task<JsonNode> ReadAsync(string tool, object? arguments = null)
        {
            var (failed, text) = await TryAsync(tool, arguments);
            Assert.False(failed, $"{tool}: {text}");
            Assert.False(text.StartsWith("Held:", StringComparison.Ordinal), $"{tool}: {text}");
            return JsonNode.Parse(text)!;
        }

        /// <summary>Held until the person says yes. What they're asked, and the answer once they have.</summary>
        public async Task<(string Asked, string Text)> AskAsync(string tool, object arguments)
        {
            var (_, held) = await TryAsync(tool, arguments);
            var (asked, failed, text) = await YesAsync(held);
            Assert.False(failed, text);
            return (asked, text);
        }

        public async Task<(string Asked, bool Failed, string Text)> YesAsync(string held)
        {
            Assert.StartsWith("Held:", held);
            using var person = await app.ApiAsync();
            var ask = Assert.Single(JsonNode.Parse(await person.GetStringAsync("/v1/assistant-asks", Ct))!["asks"]!.AsArray())!;
            (await person.PostAsync($"/v1/assistant-asks/{ask["id"]}:answer", new StringContent("{\"yes\":true}", Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();
            var (failed, text) = await TryAsync("check_on_call", new { callId = Regex.Match(held, "callId \"([^\"]+)\"").Groups[1].Value });
            return ((string)ask["says"]!, failed, text);
        }

        public ValueTask DisposeAsync() => client.DisposeAsync();
    }

    private static async Task<Helper> ConnectAsync(FeedingApp app, bool changes = true) => new(app, await McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(app.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await app.AssistantAsync(changes), ownsHttpClient: true), cancellationToken: Ct));

    [Fact]
    public async Task A_nappy_with_no_size_said_and_none_once_theyre_not_logged()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        Assert.Equal("NAPPY_SIZE_NOT_SAID", (string)(await helper.ReadAsync("log_nappy", new { wet = "NotSaid" }))["wet"]!);
        await app.SetAsync("feeding.nappy_logging", "none");
        var (failed, text) = await helper.TryAsync("log_nappy", new { wet = "NotSaid" });
        Assert.True(failed, text);
        Assert.Contains("aren't logged any more", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_formula_guide_can_be_changed_with_medicines_off()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await app.TurnAsync(Switches.Medicines, false);
        await using var helper = await ConnectAsync(app);
        var (asked, text) = await helper.AskAsync("change_formula_settings", new { feedsPerDay = 6 });
        Assert.Contains("Feeds a day: 6", asked);
        Assert.DoesNotContain("turned off", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whats_off_for_a_child_is_refused_and_said_to_be_off_rather_than_none()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.FoodAsync("Egg");
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await api.PostAsync<Sleep>($"sleeps:start?baby_id={second}", new StartSleepRequest { BabyId = second, StartTime = Rest.Ago(1), ClientId = Rest.NewId() });
        foreach (var off in (string[])[Switches.Sleep, Switches.Solids, Switches.VitaminD]) await app.TurnAsync(off, false, second);
        await using var helper = await ConnectAsync(app);
        var today = (await helper.ReadAsync("get_today", new { child = "Jay" }))["today"]!.AsObject();
        Assert.Equal([Switches.Sleep, Switches.VitaminD, Switches.Solids], today["turnedOff"]!.AsArray().Select(f => (string)f!));
        foreach (var gone in (string[])["currentSleep", "awakeSince", "sleeps", "sleepMinutes", "vitaminD"]) Assert.False(today.ContainsKey(gone), gone);
        Assert.Equal(0, (int)today["feeds"]!);
        foreach (var (tool, arguments) in new (string, object)[]
        {
            ("end_sleep", new { child = "Jay" }), ("start_sleep", new { child = "Jay" }), ("list_foods", new { child = "Jay" }), ("list_allergens", new { child = "Jay" }), ("get_vitamin_d", new { child = "Jay" }),
            ("log_solids", new { child = "Jay", foods = new[] { "Egg" } }), ("export_records", new { kind = "Sleep", from = "2026-12-01", to = "2026-12-02", child = "Jay" }), ("list_entries", new { kind = "Reaction", from = "2026-12-01", to = "2026-12-02", child = "Jay" }),
        })
        {
            var (failed, text) = await helper.TryAsync(tool, arguments);
            Assert.True(failed && (text.Contains("turned off for Jay", StringComparison.Ordinal) || tool == "log_solids"), $"{tool}: {text}");
        }

        // The other child's are as ever, and one with nothing off isn't told so.
        var theirs = (await helper.ReadAsync("get_today", new { child = "1" }))["today"]!.AsObject();
        Assert.False(theirs.ContainsKey("turnedOff"));
        Assert.True(theirs.ContainsKey("sleeps"));
        await helper.ReadAsync("list_foods", new { child = "1" });

        // A medicine is every child's, so the first being without them stops nobody else, and one without them is said so before anything is asked.
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id={second}", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        await app.TurnAsync(Switches.Medicines, false, 1);
        var (_, said) = await helper.TryAsync("change_medicine", new { id = medicine.Id, notes = "In the door of the fridge" });
        Assert.DoesNotContain("turned off", said, StringComparison.Ordinal);
        var (stopped, why) = await helper.TryAsync("add_medicine", new { name = "Ibuprofen", hoursBetween = 6, child = "1" });
        Assert.True(stopped);
        Assert.Contains("Medicines is turned off for", why, StringComparison.Ordinal);
    }

    [Fact]
    public void Everything_the_api_does_has_a_tool()
    {
        var methods = typeof(TodayReflection).Assembly.GetTypes().Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal))
            .Select(t => (FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!).SelectMany(f => f.Services).SelectMany(s => s.Methods).Select(m => m.Name).ToHashSet();
        var tools = new FeedingModule().Tools.SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttribute<RpcAttribute>()?.Names ?? []).ToHashSet();
        // A file is more than an assistant can send in a call. Clearing out can't be undone, so its permission is never an assistant's: a tool for it could only be refused.
        Assert.Equal(["ClearDeleted", "ImportRecords"], methods.Except(tools).Order());
        Assert.Empty(tools.Except(methods));
    }

    [Fact]
    public async Task Lumen_is_asked_and_its_draft_saved_only_when_the_person_agrees()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, ["--Home:TimeZone=" + Sydney, .. model.Settings]);
        await using var helper = await ConnectAsync(app);
        Assert.True((bool)(await helper.ReadAsync("get_lumen"))["on"]!);
        Assert.Equal("last 7 days", (string)(await helper.ReadAsync("preview_lumen", new { range = "Week" }))["range"]!);
        model.Uses("propose_event", new { events = new[] { new { category = "Milestone", title = "First crawl" }, new { category = "Health", title = "Fever" } } });
        var (asked, text) = await helper.AskAsync("ask_lumen", new { question = "Log a crawl", range = "Week" });
        Assert.Contains("“Log a crawl”", asked);
        var answered = JsonNode.Parse(text)!;
        var id = (int)answered["summary"]!["id"]!;
        for (var i = 0; i < 50 && answered["answering"] is not null; i++)
        {
            await Task.Delay(100, Ct);
            answered = await helper.ReadAsync("get_lumen_conversation", new { id });
        }

        // Its words once, not as a page's HTML too.
        Assert.Null(answered["messages"]![1]!["html"]);
        var draft = (int)answered["messages"]![1]!["draft"]!["id"]!;
        var (says, saved) = await helper.AskAsync("confirm_lumen_draft", new { conversationId = id, draftId = draft, rows = new[] { 1 } });
        Assert.Contains("“Fever. Health, ", says);
        Assert.DoesNotContain("First crawl", says);
        Assert.Contains("Logged 1 event", saved);
        await helper.TryAsync("pin_lumen_conversation", new { id, pinned = true });
        Assert.True((bool)(await helper.ReadAsync("list_lumen_conversations", new { words = "crawl" }))["conversations"]![0]!["pinned"]!);
        Assert.Contains("Deleted", (await helper.TryAsync("delete_lumen_conversation", new { id })).Text);
        Assert.Contains("Restored", (await helper.TryAsync("restore_lumen_conversation", new { id })).Text);
    }

    [Fact]
    public async Task What_there_is_to_take_out_is_counted()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        await helper.ReadAsync("log_nappy", new { wet = "Large" });
        Assert.Equal(1, (int)(await helper.ReadAsync("count_records"))["entries"]!);
        Assert.Equal(0, (int)(await helper.ReadAsync("count_records", new { to = "2026-01-01" }))["entries"]!);
        var kept = await helper.ReadAsync("get_records_kept");
        Assert.Equal(("Feeds and nappies", 1, 0), ((string)kept["kinds"]![0]!["name"]!, (int)kept["kinds"]![0]!["kept"]!, (int)kept["kinds"]![0]!["deleted"]!));
    }

    [Fact]
    public async Task Every_tool_says_what_it_does_and_the_guide_says_how_to_be_careful()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        var tools = (await helper.Client.ListToolsAsync(cancellationToken: Ct)).ToList();
        var ours = new FeedingModule().Tools.SelectMany(t => t.GetMethods()).Select(m => m.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()?.Name).OfType<string>().ToList();
        Assert.Empty(ours.Except(tools.Select(t => t.Name)));
        Assert.All(tools.Where(t => ours.Contains(t.Name)), t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Description), t.Name);
            if (t.Name is "list_foods" or "get_food" or "list_allergens" or "list_baby_meals" or "get_baby_meal" or "get_solids_plan" or "plan_solids") Assert.All(["named_reacted", "within_reacted", "ever suggest"], w => Assert.Contains(w, t.Description, StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(t.ProtocolTool.Annotations?.Title ?? t.ProtocolTool.Title), t.Name);
            Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint == true || t.ProtocolTool.Annotations?.DestructiveHint is not null, t.Name);
        });
        foreach (var said in (string[])["get_today", "000", "reaction", "Never work it", "wheeze", "hoarse", "swollen tongue", "swollen or tight throat", "collapse", "pale and floppy"]) Assert.Contains(said, helper.Client.ServerInstructions, StringComparison.Ordinal);
    }

    /// <summary>An assistant that doesn't say which child is told so, wherever the part runs, and nothing is logged for the one someone last looked at.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task With_two_children_what_doesnt_say_whose_it_is_isnt_logged(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        await using var helper = await ConnectAsync(app);
        // With one, nothing is said of whose it is.
        Assert.Null((await helper.ReadAsync("log_nappy", new { wet = "Large" }))["child"]);
        Assert.Null((await helper.ReadAsync("add_food", new { name = "Oats" }))["for"]);
        var (asked, text) = await helper.AskAsync("add_child", new { name = "Jay" });
        Assert.Contains("“Jay”", asked);
        var second = (int)JsonNode.Parse(text)!["id"]!;
        Assert.Contains("which child", (await helper.TryAsync("log_feed", new { breastMinutes = 12 })).Text);
        Assert.Contains("which child", (await helper.TryAsync("list_medicines")).Text);
        Assert.Equal(2, (await helper.ReadAsync("list_children"))["children"]!.AsArray().Count);
        // A page says it for itself.
        var browser = await app.SignInAsync("sam");
        using (var page = await browser.GetAsync($"/feeding/log/feed?baby={second}", Ct)) Assert.Contains($"name=\"baby\" value=\"{second}\"", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("“Jay”", (await helper.AskAsync("delete_child", new { id = second })).Asked);
        await helper.ReadAsync("log_feed", new { breastMinutes = 12 });
        Assert.Equal("Jay", (string)(await helper.ReadAsync("restore_child", new { id = second }))["name"]!);
    }

    [Fact]
    public async Task A_night_is_listed_on_the_day_it_ended()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=" + Sydney);
        using var api = await app.ApiAsync();
        await using var helper = await ConnectAsync(app);
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-12-10T10:00Z"), EndTime = Rest.At("2026-12-10T19:00Z") });
        Assert.Empty(await SleepsAsync("2026-12-10", "2026-12-10"));
        Assert.Single(await SleepsAsync("2026-12-11", "2026-12-11"));
        // As many days as it says it gives.
        Assert.Single(await SleepsAsync("2026-09-20", "2026-12-20"));
        // Under way, it's today's, whenever it began.
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney)).ToString("yyyy-MM-dd");
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        Assert.Null(Assert.Single(await SleepsAsync(now, now))!["endTime"]);
        // 92 days with the clocks put back in them are an hour more.
        Assert.Empty(await SleepsAsync("2026-02-01", "2026-05-03"));

        // Each way of asking has the same ones on the same day: under way since yesterday, over a day long, and never ended.
        await using (var db = new Npgsql.NpgsqlConnection(app.Tables))
        {
            await db.OpenAsync(Ct);
            await using var change = new Npgsql.NpgsqlCommand("""
                UPDATE "SleepSessions" SET "StartTime" = now() - interval '23 hours' WHERE "EndTime" IS NULL;
                INSERT INTO "SleepSessions" ("BabyId", "StartTime", "EndTime", "CreatedAt", "IsDeleted") VALUES (1, '2026-11-10T01:00Z', '2026-11-12T01:00Z', now(), false), (1, '2026-11-20T01:00Z', NULL, now(), false);
                """, db);
            await change.ExecuteNonQueryAsync(Ct);
        }

        foreach (var (day, many) in new[] { (now, 1), ("2026-11-10", 1), ("2026-11-12", 0), ("2026-11-20", 1), ("2026-11-21", 0), ("2026-12-11", 1), ("2026-12-10", 0) })
        {
            Assert.Equal((day, many), (day, (await SleepsAsync(day, day)).Count));
            var file = await api.GetStringAsync($"/feeding/v1/files/export?kind={(int)FileKind.Sleeps}&time_zone={Sydney}&first={day}&last={day}", Ct);
            Assert.Equal((day, many), (day, file.Trim().Split("\r\n").Length - 1));
        }

        async Task<JsonArray> SleepsAsync(string from, string to) => (await helper.ReadAsync("list_entries", new { kind = "Sleep", from, to }))["entries"]!.AsArray();
    }

    /// <summary>What's every child's, and so is asked of nobody in particular.</summary>
    private static readonly string[] Shared = ["add_baby_meal", "add_food", "change_baby_meal", "change_food", "delete_baby_meal", "delete_food", "delete_medicine", "restore_baby_meal", "restore_food", "restore_medicine"];

    private static IEnumerable<MethodInfo> OurTools() => new FeedingModule().Tools.Where(t => t.Name != "LumenTools").SelectMany(t => t.GetMethods()).Where(m => m.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>() is not null);
    private static string NameOf(MethodInfo tool) => tool.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()!.Name!;
    private static bool TakesChild(MethodInfo tool) => tool.GetParameters().Any(p => p.Name == "child");

    /// <summary>A new tool that calls a method about one child, itself or in what it asks, has to take whose it is or be on a list above.</summary>
    [Fact]
    public void Every_tool_about_a_child_takes_whose_it_is()
    {
        var about = typeof(TodayReflection).Assembly.GetTypes().Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal)).Select(t => (FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!)
            .SelectMany(f => f.Services).SelectMany(s => s.Methods).Where(m => m.InputType.FindFieldByName("baby_id") is not null).Select(m => m.Name).ToHashSet();
        static IReadOnlyList<string> Called(MemberInfo? of) => of?.GetCustomAttribute<RpcAttribute>()?.Names ?? [];
        var tools = OurTools().Select(t => (Name: NameOf(t), Takes: TakesChild(t), Itself: Called(t),
            Says: t.GetCustomAttribute<AsksFirstAttribute>()?.Says is { } says ? Called(t.DeclaringType!.GetMethod(says, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)) : null)).ToList();
        Assert.Equal(Shared.Order(StringComparer.Ordinal), tools.Where(t => !t.Takes && t.Itself.Concat(t.Says ?? []).Any(about.Contains)).Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools.Where(t => t.Takes), t => Assert.True(t.Itself.Any(about.Contains) && t.Itself.Contains("ListBabies") && t.Says?.Contains("ListBabies") != false, t.Name));
    }

    /// <summary>Not said, it's refused with who there are, whatever else is wrong with it, and nothing is recorded for anyone.</summary>
    [Fact]
    public async Task With_several_children_every_tool_about_one_asks_which()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        await ChildrenTests.PutAwayAsync(api, home.Robin);
        async Task<int> KeptAsync() => (await api.GetAsync<GetRecordsKeptResponse>("files/kept")).Kinds.Sum(k => k.Kept);
        var before = await KeptAsync();
        var ours = OurTools().Where(t => !t.Name.Contains("Lumen", StringComparison.Ordinal)).Select(NameOf).Except(Shared).Except(["list_first_foods", "add_first_foods", "list_food_kinds", "get_room", "get_room_temperatures", "get_records_kept", "list_children", "add_child", "delete_child", "restore_child"]).ToHashSet();
        Assert.True(ours.Count > 40);
        foreach (var tool in (await helper.Client.ListToolsAsync(cancellationToken: Ct)).Where(t => ours.Contains(t.Name)))
        {
            var schema = tool.ProtocolTool.InputSchema;
            var values = new Dictionary<string, object?>();
            if (schema.TryGetProperty("required", out var required)) foreach (var name in required.EnumerateArray().Select(r => r.GetString()!)) values[name] = Some(name, schema.GetProperty("properties").GetProperty(name));
            var (_, text) = await helper.TryAsync(tool.Name, values);
            Assert.True(text.Contains("which child", StringComparison.Ordinal) && text.Contains("“Wren”", StringComparison.Ordinal) && text.Contains("“Jay”", StringComparison.Ordinal) && text.Contains($"“Robin” (id {home.Robin}, put away)", StringComparison.Ordinal), $"{tool.Name}: {text}");
        }

        Assert.Equal(before, await KeptAsync());
        Assert.Contains("list_children", (await helper.TryAsync("log_feed", new { formulaMl = 60, child = "Sam" })).Text);

        static object Some(string name, System.Text.Json.JsonElement of) => of.TryGetProperty("enum", out var choices) ? choices[0].GetString()! : of.GetProperty("type").ToString() switch
        {
            "integer" or "number" => 1,
            "array" => Array.Empty<int>(),
            _ => name is "from" or "to" or "date" ? "2026-12-01" : name is "start" or "end" ? "2026-12-01 10:00" : name == "id" ? "food-1" : "Some",
        };
    }

    /// <summary>Said, it's that child's and nobody else's, and every answer and question says whose first.</summary>
    [Fact]
    public async Task A_tool_told_whose_is_about_that_child_and_says_so()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, ["--Home:TimeZone=" + Sydney]);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        var brunch = (await api.PostAsync<Meal>("meals?baby_id=1", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = home.Pear } } })).Id;
        var medicine = (await api.PostAsync<Medicine>($"medicines?baby_id={home.Jay}", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 })).Id;
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        string Ago(int hours) => now.AddHours(-hours).ToString("yyyy-MM-dd HH:mm");
        var (from, to) = (now.AddDays(-2).ToString("yyyy-MM-dd"), now.ToString("yyyy-MM-dd"));
        var used = new HashSet<string>();

        async Task<JsonNode?> ForJayAsync(string tool, object call, bool asks = false)
        {
            used.Add(tool);
            var values = call.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(call));
            values["child"] = "jay";
            string text;
            if (asks)
            {
                (var asked, text) = await helper.AskAsync(tool, values);
                Assert.StartsWith("For “Jay”: ", asked, StringComparison.Ordinal);
            }
            else
            {
                (var failed, text) = await helper.TryAsync(tool, values);
                Assert.False(failed || text.StartsWith("Held:", StringComparison.Ordinal), $"{tool}: {text}");
            }

            if (tool == "export_records") Assert.Contains("Jay", text, StringComparison.Ordinal);
            else if (text.StartsWith('{')) Assert.True((string?)JsonNode.Parse(text)!["child"] == "Jay", $"{tool}: {text}");
            else Assert.StartsWith("For “Jay”: ", text, StringComparison.Ordinal);
            return text.StartsWith('{') ? JsonNode.Parse(text) : null;
        }

        var feed = (int)(await ForJayAsync("log_feed", new { breastMinutes = 5 }))!["id"]!;
        await ForJayAsync("change_feed", new { id = feed, breastMinutes = 6 });
        var nappy = (int)(await ForJayAsync("log_nappy", new { wet = "Large" }))!["id"]!;
        await ForJayAsync("change_nappy", new { id = nappy, notes = "Fine" });
        await ForJayAsync("start_sleep", new { });
        await ForJayAsync("end_sleep", new { });
        var sleep = (int)(await ForJayAsync("log_sleep", new { start = Ago(9), end = Ago(8) }))!["id"]!;
        await ForJayAsync("change_sleep", new { id = sleep, end = Ago(7) });
        var dose = (int)(await ForJayAsync("log_dose", new { medicineId = medicine }))!["dose"]!["id"]!;
        await ForJayAsync("log_dose", new { medicineId = medicine }, asks: true);
        await ForJayAsync("change_dose", new { id = dose, time = Ago(5) }, asks: true);
        await ForJayAsync("add_medicine", new { name = "Ibuprofen", hoursBetween = 6 }, asks: true);
        await ForJayAsync("change_medicine", new { id = medicine, active = false }, asks: true);
        var weight = (int)(await ForJayAsync("log_measurement", new { weightKg = 6.4 }))!["id"]!;
        await ForJayAsync("change_measurement", new { id = weight, weightKg = 6.5 });
        var laugh = (int)(await ForJayAsync("log_event", new { title = "First laugh", category = "Milestone" }))!["id"]!;
        await ForJayAsync("change_event", new { id = laugh, notes = "Loud" });
        var eaten = (string)(await ForJayAsync("log_solids", new { foodIds = new[] { home.Pear } }))!["servings"]![0]!["id"]!;
        await ForJayAsync("change_solids", new { id = eaten, notes = "Loved it" });
        await ForJayAsync("change_sitting", new { id = eaten, notes = "Half" });
        await ForJayAsync("delete_sitting", new { id = eaten });
        await ForJayAsync("restore_sitting", new { id = eaten });
        var hives = (int)(await ForJayAsync("log_reaction", new { description = "Hives", severity = "Mild", foodIds = new[] { home.Egg, home.Nut } }))!["id"]!;
        await ForJayAsync("change_reaction", new { id = hives, foodIds = new[] { home.Egg } }, asks: true);
        await ForJayAsync("delete_entry", new { kind = "Reaction", id = hives }, asks: true);
        await ForJayAsync("restore_entry", new { kind = "Reaction", id = hives });
        await ForJayAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = new[] { home.Pear }, mealIds = Array.Empty<int>() });
        await ForJayAsync("change_baby", new { notes = "Eczema" }, asks: true);
        await ForJayAsync("change_formula_settings", new { feedsPerDay = 6, adjustmentPercent = 10 }, asks: true);

        foreach (var tool in (string[])["get_today", "get_vitamin_d", "list_milks", "get_likely_next", "get_formula_guide", "get_growth", "list_medicines", "get_baby", "list_foods", "list_allergens", "list_baby_meals", "count_records"]) await ForJayAsync(tool, new { });
        foreach (var tool in (string[])["get_timeline", "get_daily_totals", "get_dose_totals", "get_solids_weeks", "get_solids_plan"]) await ForJayAsync(tool, new { from, to });
        await ForJayAsync("list_entries", new { kind = "Feed", from, to });
        await ForJayAsync("export_records", new { kind = "Feed", from, to });
        await ForJayAsync("get_entry", new { kind = "Feed", id = feed });
        await ForJayAsync("find_events", new { words = "laugh" });
        await ForJayAsync("get_sitting", new { id = eaten });
        Assert.Equal("FOOD_STATE_REACTED", (string)(await ForJayAsync("get_food", new { id = home.Egg }))!["state"]!);
        await ForJayAsync("get_baby_meal", new { id = brunch });
        // Every one there is, so that a new one is tried too.
        Assert.Equal(OurTools().Where(TakesChild).Select(NameOf).Order(StringComparer.Ordinal), used.Order(StringComparer.Ordinal));

        // None of it is Wren's, by name or by id, and Jay's isn't found as hers.
        Assert.Empty((await helper.ReadAsync("get_timeline", new { from, to, child = "Wren" }))["entries"]!.AsArray());
        Assert.NotEqual("FOOD_STATE_REACTED", (string)(await helper.ReadAsync("get_food", new { id = home.Egg, child = "1" }))["state"]!);
        Assert.Equal("", (await api.GetAsync<Baby>("baby?baby_id=1")).Notes);
        Assert.StartsWith("Not found", (await helper.TryAsync("change_feed", new { id = feed, formulaMl = 60, child = "Wren" })).Text);
    }

    /// <summary>A food or a meal is every child's: the question is about each who isn't put away, by name, the yes is to each one's own, and the answer says nothing that's only one's.</summary>
    [Fact]
    public async Task A_shared_food_or_meal_is_asked_about_over_every_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        await AlsoForTests.ReactedAsync(api, 1, home.Nut);
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        await AlsoForTests.ReactedAsync(api, home.Robin, home.Pear);
        await ChildrenTests.PutAwayAsync(api, home.Robin);
        static object In(params int[] foods) => foods.Select(f => new { foodId = f }).ToArray();

        var (asked, text) = await helper.AskAsync("add_baby_meal", new { name = "Brunch", foods = In(home.Egg, home.Nut) });
        Assert.StartsWith("For every child: Add the meal “Brunch”. “Wren”: A reaction to “Peanut”", asked, StringComparison.Ordinal);
        Assert.Contains("“Jay”: A reaction to “Egg”", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("Robin", asked, StringComparison.Ordinal);
        var brunch = JsonNode.Parse(text)!;
        Assert.Equal("every child", (string)brunch["for"]!);
        Assert.Null(brunch["reacted"]);

        // Pear is only Robin's, who's put away.
        var plain = (int)(await helper.ReadAsync("add_baby_meal", new { name = "Fruit", foods = In(home.Pear) }))["id"]!;
        // Read about Jay's egg, and Wren has reacted to it since.
        var (_, held) = await helper.TryAsync("change_baby_meal", new { id = plain, foods = In(home.Pear, home.Egg) });
        await AlsoForTests.ReactedAsync(api, 1, home.Egg);
        Assert.Contains("has changed since they said yes", (await helper.YesAsync(held)).Text);
        Assert.Single((await api.GetAsync<Meal>($"meals/{plain}?baby_id=1")).Foods);
        var ask = Assert.Single(JsonNode.Parse(await api.GetStringAsync("/v1/assistant-asks", Ct))!["asks"]!.AsArray())!;
        Assert.StartsWith("For every child: Put “Egg” in “Fruit”. “Wren”: A reaction to “Egg”", (string)ask["says"]!, StringComparison.Ordinal);
        (await api.PostAsync($"/v1/assistant-asks/{ask["id"]}:answer", new StringContent("{\"yes\":false}", Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();
        await helper.AskAsync("change_baby_meal", new { id = plain, foods = In(home.Pear, home.Egg) });
        Assert.Equal(2, (await api.GetAsync<Meal>($"meals/{plain}?baby_id=1")).Foods.Count);

        (asked, text) = await helper.AskAsync("add_food", new { name = "Peanut toast" });
        Assert.StartsWith("For every child: Add the food “Peanut toast”", asked, StringComparison.Ordinal);
        Assert.Contains("“Wren”: A reaction to “Peanut”", asked, StringComparison.Ordinal);
        var toast = JsonNode.Parse(text)!;
        Assert.Equal("every child", (string)toast["for"]!);
        Assert.Null(toast["state"]);
        Assert.Null(toast["namedReacted"]);
        (asked, _) = await helper.AskAsync("change_food", new { id = (int)toast["id"]!, name = "Egg toast" });
        Assert.StartsWith("For every child: Call “Peanut toast” “Egg toast”. “Wren”: A reaction to “Egg”", asked, StringComparison.Ordinal);
        Assert.Contains("“Jay”: A reaction to “Egg”", asked, StringComparison.Ordinal);
        (asked, text) = await helper.AskAsync("delete_food", new { id = (int)toast["id"]! });
        Assert.StartsWith("For every child: Delete the food “Egg toast”", asked, StringComparison.Ordinal);
        Assert.StartsWith("For every child: Deleted.", text, StringComparison.Ordinal);
        Assert.Equal("every child", (string)(await helper.ReadAsync("restore_food", new { id = (int)toast["id"]! }))["for"]!);
        (asked, _) = await helper.AskAsync("delete_baby_meal", new { id = plain });
        Assert.StartsWith("For every child: Delete the meal “Fruit”", asked, StringComparison.Ordinal);
        Assert.Equal("every child", (string)(await helper.ReadAsync("restore_baby_meal", new { id = plain }))["for"]!);
    }

    /// <summary>What they're asked, without the list of what the assistant sent that Foyer shows below it.</summary>
    private static string Question(string asked) => asked.Split('\n')[0].TrimEnd();

    /// <summary>Its name, usual limits and notes are the household's. Whether it's given, and limits of a child's own, are that child's: each question says which, and nobody else's changes.</summary>
    [Fact]
    public async Task A_medicine_is_changed_for_one_child_or_for_every_child_and_the_question_says_which()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        Task<Medicine> OfAsync(int id, int baby) => api.GetAsync<Medicine>($"medicines/{id}?baby_id={baby}");

        var (asked, text) = await helper.AskAsync("add_medicine", new { name = "Paracetamol", hoursBetween = 4, child = "Wren" });
        Assert.StartsWith("For “Wren”: Add the medicine “Paracetamol”. At least 4h apart. No notes. Its name, limits and notes are for every child", asked, StringComparison.Ordinal);
        var id = (int)JsonNode.Parse(text)!["id"]!;
        Assert.Equal((true, false), ((await OfAsync(id, 1)).Active, (await OfAsync(id, home.Jay)).ForBaby.Said));
        // There already, so it's not added again: what's to be said is that he has it.
        Assert.Contains("change_medicine with active true", (await helper.TryAsync("add_medicine", new { name = " paracetamol", hoursBetween = 6, child = "Jay" })).Text);

        // Limits for one nobody has said has it: whether he does is asked, not taken as read.
        var (failed, refused) = await helper.TryAsync("change_medicine", new { id, ownHoursBetween = 8, child = "Jay" });
        Assert.True(failed);
        Assert.Contains("Nobody has said “Jay” has “Paracetamol”", refused, StringComparison.Ordinal);
        (asked, _) = await helper.AskAsync("change_medicine", new { id, active = true, child = "Jay" });
        Assert.Equal("For “Jay”: Change the medicine “Paracetamol”. They have it, and may be given it by these limits: At least 4h apart.", Question(asked));

        // One of the two that go together is never made up.
        (failed, refused) = await helper.TryAsync("change_medicine", new { id, ownMaxDoses = 3, child = "Jay" });
        Assert.True(failed);
        Assert.Contains("ownPeriodHours", refused, StringComparison.Ordinal);
        (asked, text) = await helper.AskAsync("change_medicine", new { id, ownHoursBetween = 8, ownMaxDoses = 3, ownPeriodHours = 24, ownNotes = "Kidneys", child = "Jay" });
        Assert.Equal("For “Jay”: Change the medicine “Paracetamol”. Limits of their own: 8h apart, at most 3 in 24h. They had none. What counts for them: At least 8h apart, at most 3 in 24h. It was: At least 4h apart. Notes of their own: “Kidneys”. They had none.", Question(asked));
        Assert.Equal((8, "Jay"), ((int)JsonNode.Parse(text)!["forBaby"]!["limits"]!["intervalHours"]!, (string)JsonNode.Parse(text)!["child"]!));
        var wrens = await OfAsync(id, 1);
        Assert.Equal((4, false, "", true), (wrens.ForBaby.Limits.IntervalHours, wrens.ForBaby.HasMaxDoses, wrens.ForBaby.Notes, wrens.Active));
        // As it is already: nothing to ask.
        await helper.ReadAsync("change_medicine", new { id, ownHoursBetween = 8, child = "Jay" });

        // The household's, with nobody named. The answer has nothing that's one child's.
        (asked, text) = await helper.AskAsync("change_medicine", new { id, hoursBetween = 5 });
        Assert.Equal("For every child: Change the medicine “Paracetamol”. At least 5h apart. It was: At least 4h apart. Limits a child has of their own stay.", Question(asked));
        var changed = JsonNode.Parse(text)!;
        Assert.Equal("every child", (string)changed["for"]!);
        foreach (var name in (string[])["active", "status", "forBaby"]) Assert.Null(changed[name]);
        Assert.Equal((5, 8), ((await OfAsync(id, 1)).ForBaby.Limits.IntervalHours, (await OfAsync(id, home.Jay)).ForBaby.Limits.IntervalHours));

        // Both at once, each said for whom.
        (asked, _) = await helper.AskAsync("change_medicine", new { id, name = "Panadol", active = false, child = "Jay" });
        Assert.Equal("For every child: Change the medicine “Paracetamol”. Call it “Panadol”. For “Jay”: No longer given.", Question(asked));
        Assert.Equal((true, false), ((await OfAsync(id, 1)).Active, (await OfAsync(id, home.Jay)).Active));

        // His own are taken away, and the usual counts again.
        (asked, _) = await helper.AskAsync("change_medicine", new { id, ownHoursBetween = 0, ownMaxDoses = 0, ownNotes = "", child = "Jay" });
        Assert.Equal("For “Jay”: Change the medicine “Panadol”. No limits of their own. They were: 8h apart, at most 3 in 24h. What counts for them: At least 5h apart. It was: At least 8h apart, at most 3 in 24h. No notes of their own. They were: “Kidneys”.", Question(asked));
        var jays = await OfAsync(id, home.Jay);
        Assert.Equal((false, false, false, "", 5), (jays.ForBaby.HasIntervalHours, jays.ForBaby.HasMaxDoses, jays.ForBaby.HasPeriodHours, jays.ForBaby.Notes, jays.ForBaby.Limits.IntervalHours));

        (asked, text) = await helper.AskAsync("delete_medicine", new { id });
        Assert.StartsWith("For every child: Delete the medicine “Panadol”", asked, StringComparison.Ordinal);
        Assert.StartsWith("For every child: Deleted.", text, StringComparison.Ordinal);
        (asked, text) = await helper.AskAsync("restore_medicine", new { id });
        Assert.Equal("For every child: Bring back the medicine “Panadol”. At least 5h apart. No notes. Each child has it, or doesn't, as before.", Question(asked));
        Assert.Equal("every child", (string)JsonNode.Parse(text)!["for"]!);
        Assert.Null(JsonNode.Parse(text)!["active"]);
        Assert.Equal((true, false), ((await OfAsync(id, 1)).Active, (await OfAsync(id, home.Jay)).Active));
    }

    /// <summary>What one child is given is never taken for the other's: not a medicine, nor vitamin D on a feed.</summary>
    [Fact]
    public async Task A_dose_or_a_feed_goes_by_whether_that_child_has_the_medicine()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        async Task<int> MadeAsync(string name, int hours) => (await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = name, Active = true, IntervalHours = hours })).Id;
        var (paracetamol, iron, _) = (await MadeAsync("Paracetamol", 4), await MadeAsync("Iron", 4), await MadeAsync("Vitamin D", 20));

        var (asked, text) = await helper.AskAsync("log_dose", new { medicineId = paracetamol, child = "Jay" });
        Assert.StartsWith("For “Jay”: Record that “Paracetamol” was given", asked, StringComparison.Ordinal);
        Assert.Contains("Nobody has said this child has it.", asked, StringComparison.Ordinal);
        var dose = (int)JsonNode.Parse(text)!["dose"]!["id"]!;
        // Recorded, and that says nothing of whether he has it, nor of when she may.
        Assert.Null(JsonNode.Parse(text)!["medicine"]!["active"]);
        Assert.Equal(MedicineState.Safe, (await api.GetAsync<Medicine>($"medicines/{paracetamol}?baby_id=1")).Status.State);
        // Put right to another he isn't said to have.
        Assert.EndsWith("Nobody has said this child has it.", Question((await helper.AskAsync("change_dose", new { id = dose, medicineId = iron, child = "Jay" })).Asked), StringComparison.Ordinal);
        await helper.ReadAsync("log_dose", new { medicineId = iron, child = "Wren" });

        await helper.ReadAsync("log_feed", new { breastMinutes = 5, vitaminD = true, child = "Jay" });
        (asked, _) = await helper.AskAsync("log_feed", new { breastMinutes = 5, vitaminD = true, child = "Jay" });
        Assert.StartsWith("For “Jay”: Record a feed with vitamin D", asked, StringComparison.Ordinal);
        Assert.Contains("it needs 20h", asked, StringComparison.Ordinal);
        static string When(double ago) => DateTime.UtcNow.AddHours(-ago).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var hers = (int)(await helper.ReadAsync("log_feed", new { breastMinutes = 5, vitaminD = true, child = "Wren" }))!["id"]!;
        // Moved, or ticked later, it's as much a dose. Anything else about the feed changes without being asked.
        await helper.ReadAsync("change_feed", new { id = hers, breastMinutes = 6, child = "Wren" });
        var before = (int)(await helper.ReadAsync("log_feed", new { breastMinutes = 5, time = When(3), child = "Wren" }))!["id"]!;
        (asked, _) = await helper.AskAsync("change_feed", new { id = before, vitaminD = true, child = "Wren" });
        Assert.StartsWith("For “Wren”: Change a feed to one with vitamin D", asked, StringComparison.Ordinal);
        Assert.Contains("it needs 20h", asked, StringComparison.Ordinal);

        // The nappy of a visit moves its feed.
        int both;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<Feeding.Data.FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var visit = new Feeding.Models.FeedingEntry { BabyId = 1, DateTime = DateTime.UtcNow.AddHours(-60), IsBF = true, VitaminDAdministered = true, WetNappies = Feeding.Models.NappiesType.S };
            db.Add(visit);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            both = visit.Id;
        }

        await helper.ReadAsync("change_nappy", new { id = both, wet = "Large", child = "Wren" });
        (asked, _) = await helper.AskAsync("change_nappy", new { id = both, time = When(2), child = "Wren" });
        Assert.StartsWith("For “Wren”: Change a nappy to one with vitamin D", asked, StringComparison.Ordinal);
    }

    /// <summary>A food is every child's, though it was logged for one.</summary>
    [Fact]
    public async Task A_new_food_is_said_to_be_in_every_childs_list()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        // With one child it answers as it did.
        Assert.Null((await helper.ReadAsync("log_solids", new { newFoods = new[] { new { name = "Oats" } } }))["note"]);
        var home = await AlsoForTests.HomeAsync(api);
        static object New(params string[] names) => names.Select(name => new { name }).ToArray();
        const string Kiwi = "“Kiwi” is in the household's list of foods, for every child.";
        var eaten = await helper.ReadAsync("log_solids", new { newFoods = New("Kiwi"), child = "Jay" });
        Assert.Equal(("Jay", Kiwi), ((string)eaten["child"]!, (string)eaten["note"]!));
        Assert.Null((await helper.ReadAsync("log_solids", new { foodIds = new[] { home.Pear }, child = "Jay" }))["note"]);
        var sitting = await helper.ReadAsync("change_sitting", new { id = (string)eaten["servings"]![0]!["id"]!, newFoods = New("Mango", "Plum"), child = "Jay" });
        Assert.Equal("“Mango” and “Plum” are in the household's list of foods, for every child.", (string)sitting["note"]!);
        // Asked about others, the question says so too.
        await AlsoForTests.ReactedAsync(api, 1, home.Egg);
        var (asked, text) = await helper.AskAsync("log_solids", new { newFoods = New("Kiwi"), foodIds = new[] { home.Egg }, child = "Jay", alsoFor = new[] { "Wren" } });
        Assert.EndsWith("“Kiwi” goes in the household's list of foods, for every child.", Question(asked), StringComparison.Ordinal);
        Assert.Equal(Kiwi, (string)JsonNode.Parse(text)!["note"]!);
    }

    /// <summary>The tools run in the front, wherever the part does.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Today_is_read_and_a_day_is_logged_in_the_familys_own_time(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split, "--Home:TimeZone=" + Sydney);
        await using var helper = await ConnectAsync(app);
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        var (today, hourAgo) = (now.ToString("yyyy-MM-dd"), now.AddHours(-1));
        var feed = await helper.ReadAsync("log_feed", new { breastMinutes = 12, formulaMl = 60, vitaminD = true, time = hourAgo.ToString("yyyy-MM-dd HH:mm") });
        // With its offset, so nobody takes it for another zone's.
        Assert.Equal(hourAgo.ToString("yyyy-MM-ddTHH:mm:00zzz"), (string)feed["time"]!);
        await helper.ReadAsync("log_nappy", new { wet = "Large", dirty = "Small", colour = "Yellow" });
        var start = await helper.ReadAsync("start_sleep");
        Assert.Null(start["endTime"]);
        var read = await helper.ReadAsync("get_today");
        Assert.StartsWith(today, (string)read["now"]!);
        // Just after midnight an hour ago was yesterday, and so was its vitamin D.
        Assert.Equal((60, hourAgo.Date == now.Date), ((int)read["today"]!["lastFeed"]!["formulaMl"]!, (bool)read["today"]!["vitaminD"]!));
        Assert.NotNull(read["today"]!["currentSleep"]);
        Assert.NotNull((await helper.ReadAsync("end_sleep"))["endTime"]);
        Assert.Contains("No sleep", (await helper.TryAsync("end_sleep")).Text);
        await helper.ReadAsync("log_measurement", new { weightKg = 6.4 });
        await helper.ReadAsync("log_event", new { title = "First laugh", category = "Milestone" });
        await helper.ReadAsync("log_sleep", new { start = now.AddHours(-5).ToString("yyyy-MM-dd HH:mm"), end = now.AddHours(-4).ToString("yyyy-MM-dd HH:mm") });
        var entries = (await helper.ReadAsync("get_timeline", new { from = now.AddDays(-1).ToString("yyyy-MM-dd"), to = today }))["entries"]!.AsArray();
        Assert.Equal(["Event", "Feed", "Measurement", "Nappy", "Sleep", "Sleep"], entries.Select(e => (string)e!["kind"]!).Order());

        // Only what's given changes.
        var changed = await helper.ReadAsync("change_feed", new { id = (int)feed["id"]!, formulaMl = 90 });
        Assert.Equal((90, 12), ((int)changed["formulaMl"]!, (int)changed["breastMinutes"]!));
        Assert.Equal((string)feed["time"]!, (string)changed["time"]!);
        Assert.Contains("Deleted", (await helper.TryAsync("delete_entry", new { kind = "Feed", id = (int)feed["id"]! })).Text);
        Assert.Contains("Restored", (await helper.TryAsync("restore_entry", new { kind = "Feed", id = (int)feed["id"]! })).Text);
        Assert.Equal(90, (int)(await helper.ReadAsync("get_entry", new { kind = "Feed", id = (int)feed["id"]! }))["formulaMl"]!);
        Assert.Single((await helper.ReadAsync("list_entries", new { kind = "Nappy", from = today, to = today }))["entries"]!.AsArray());
        Assert.True((await helper.TryAsync("log_feed", new { formulaMl = 60, time = "half past two" })).Failed);
    }

    [Fact]
    public async Task What_could_hurt_is_asked_first_in_words()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        var (asked, made) = await helper.AskAsync("add_medicine", new { name = "Paracetamol", hoursBetween = 4, maxDoses = 4, periodHours = 24 });
        Assert.Contains("“Paracetamol”", asked);
        Assert.Contains("4h apart, at most 4 in 24h", asked);
        var id = (int)JsonNode.Parse(made)!["id"]!;
        // Giving one is what happened, so it's kept, with when the next may be.
        var dose = await helper.ReadAsync("log_dose", new { medicineId = id });
        Assert.Equal("MEDICINE_STATE_WAITING", (string)dose["medicine"]!["status"]!["state"]!);
        Assert.NotNull(dose["medicine"]!["status"]!["nextDoseTime"]);
        // Another so soon is theirs to say yes to, with why. Sent again, it's the same one and isn't asked about.
        var again = Guid.NewGuid().ToString();
        var (early, _) = await helper.AskAsync("log_dose", new { medicineId = id, clientId = again });
        Assert.Contains("“Paracetamol” was given at", early);
        Assert.Contains("needs 4h between doses", early);
        // Said yes to later, it's still this medicine at this time. What only makes it happen once isn't shown.
        Assert.Contains($"\nMedicine: {id} (an id)", early);
        Assert.Matches(@"\nTime: \d+ \w+ \d{4}, \d+:\d\d [ap]m \(UTC\+10:00\)", early);
        Assert.DoesNotContain(again, early);
        await helper.ReadAsync("log_dose", new { medicineId = id, clientId = again });
        // The same id on another kind of record says nothing about this one.
        var onAFeed = Guid.NewGuid().ToString();
        await helper.ReadAsync("log_feed", new { breastMinutes = 5, vitaminD = true, time = $"{DateTime.UtcNow.AddDays(-3):yyyy-MM-dd} 10:00", clientId = onAFeed });
        var (alike, _) = await helper.AskAsync("log_dose", new { medicineId = id, clientId = onAFeed });
        Assert.StartsWith("Record that", alike);
        await helper.AskAsync("add_medicine", new { name = "Vitamin D", hoursBetween = 20 });
        await helper.ReadAsync("log_feed", new { breastMinutes = 5, vitaminD = true });
        var (second, _) = await helper.AskAsync("log_feed", new { breastMinutes = 6, vitaminD = true });
        Assert.Contains("needs 20h between doses", second);
        await helper.ReadAsync("log_feed", new { breastMinutes = 7 });
        var (guide, _) = await helper.AskAsync("change_formula_settings", new { feedsPerDay = 6, adjustmentPercent = 20 });
        Assert.Contains("Feeds a day: 6. It was: ", guide);
        Assert.Contains("Adjustment: 20%. It was: 0%.", guide);
        await helper.ReadAsync("change_formula_settings", new { feedsPerDay = 6 });
        Assert.Contains("Feeds a day: one every 3 hours. It was: 6.", (await helper.AskAsync("change_formula_settings", new { hoursBetweenFeeds = 3 })).Asked);
        // Its notes are where an amount is kept, so they're seen whole, however long.
        var amount = string.Concat(Enumerable.Repeat("With food. ", 12)) + "10 mL";
        var (told, baby) = await helper.AskAsync("change_baby", new { birthDate = "2026-06-01", notes = "Eczema" });
        Assert.Contains("Date of birth: “01/06/2026”. It was: “Not said”.", told);
        Assert.DoesNotContain("Name:", told);
        Assert.Contains("2026-06-01", baby);
        var noted = await helper.AskAsync("change_medicine", new { id, notes = amount });
        Assert.Contains("10 mL", noted.Asked);
        Assert.Equal(amount, (string)JsonNode.Parse(noted.Text)!["notes"]!);
        noted = await helper.AskAsync("change_medicine", new { id, notes = "" });
        Assert.Contains("10 mL", noted.Asked);
        Assert.Contains("2.5 mL", (await helper.AskAsync("add_medicine", new { name = "Drops", hoursBetween = 6, notes = "2.5 mL" })).Asked);
        Assert.Contains("6h apart", (await helper.AskAsync("change_medicine", new { id, hoursBetween = 6 })).Asked);
        Assert.Contains("Paracetamol", (await helper.AskAsync("delete_entry", new { kind = "Dose", id = (int)dose["dose"]!["id"]! })).Asked);
        Assert.Contains("“Paracetamol”", (await helper.AskAsync("delete_medicine", new { id })).Asked);
        // With another of its name since, there'd be two, each with its own limits.
        using var api = await app.ApiAsync();
        var other = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "paracetamol", Active = true, IntervalHours = 8 });
        Assert.Contains("already", (await helper.TryAsync("restore_medicine", new { id })).Text);
        Assert.Equal(["name"], (await api.RefusedAsync(HttpMethod.Post, $"medicines/{id}:restore")).Keys);
        using (await api.DeleteAsync($"/feeding/v1/medicines/{other.Id}", Ct)) { }
        // What it brings back is a limit, so it's seen.
        Assert.Contains("6h apart", (await helper.AskAsync("restore_medicine", new { id })).Asked);

        var egg = (int)(await helper.ReadAsync("add_food", new { name = "Egg", allergen = true }))["id"]!;
        var toast = (int)(await helper.ReadAsync("add_food", new { name = "Eggy toast", madeFrom = new[] { egg } }))["id"]!;
        var reaction = await helper.ReadAsync("log_reaction", new { description = "Hives", severity = "Mild", foodIds = new[] { egg } });
        // Nothing it may be in is planned unless the person says so.
        var (whether, _) = await helper.AskAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = new[] { toast }, mealIds = Array.Empty<int>() });
        Assert.Contains("Plan “Eggy toast” for lunch on 04/05/2031. A reaction to “Eggy toast”, or to something that counts with it, is recorded. Ask your doctor", whether);
        Assert.Contains("“Hives”", (await helper.AskAsync("delete_entry", new { kind = "Reaction", id = (int)reaction["id"]! })).Asked);
        Assert.Contains("“Egg”", (await helper.AskAsync("delete_food", new { id = egg })).Asked);
        Assert.StartsWith("Not found", (await helper.TryAsync("delete_food", new { id = 99999 })).Text);
    }

    /// <summary>An assistant has no way of its own to say yes: the person is asked, with each food named, and what they weren't asked about isn't done.</summary>
    [Fact]
    public async Task Whats_been_reacted_to_is_the_persons_to_say_yes_to()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var (egg, pear, oats) = ((await api.FoodAsync("Egg", allergen: true)).Id, (await api.FoodAsync("Pear")).Id, (await api.FoodAsync("Oats")).Id);
        var porridge = (await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats } } })).Id;
        await FoodsTests.ReactedAsync(app, egg);
        async Task<int> PlannedAsync() => (await api.GetAsync<ListPlannedMealsResponse>("plans?first=2031-05-04&last=2031-05-04")).PlannedMeals.Sum(m => m.Items.Count);
        static object In(params int[] foods) => foods.Select(f => new { foodId = f }).ToArray();

        // It can't say so itself.
        Assert.Contains("doesn't take evenIfReacted", (await helper.TryAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = new[] { egg, pear }, mealIds = Array.Empty<int>(), evenIfReacted = new[] { egg } })).Text);
        var (_, held) = await helper.TryAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = new[] { egg, pear }, mealIds = Array.Empty<int>() });
        Assert.StartsWith("Held:", held);
        Assert.Equal(0, await PlannedAsync());
        // Their yes was to egg. With pear reacted to since, it's another question.
        await FoodsTests.ReactedAsync(app, pear);
        Assert.Contains("has changed since they said yes", (await helper.YesAsync(held)).Text);
        Assert.Equal(0, await PlannedAsync());
        // The new question is theirs to answer in turn, and names both.
        var ask = Assert.Single(JsonNode.Parse(await api.GetStringAsync("/v1/assistant-asks", Ct))!["asks"]!.AsArray())!;
        Assert.Contains("“Egg” and “Pear”", (string)ask["says"]!);
        (await api.PostAsync($"/v1/assistant-asks/{ask["id"]}:answer", new StringContent("{\"yes\":false}", Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();

        var eggs = JsonNode.Parse((await AskedAsync("add_baby_meal", new { name = "Brunch", foods = In(egg, oats) }, "Add the meal “Brunch”", "“Egg”")).Text)!;
        await AskedAsync("change_baby_meal", new { id = porridge, foods = In(oats, egg) }, "Put “Egg” in “Porridge”", "ask your doctor");
        // It's in there now, so nothing is new.
        await helper.ReadAsync("change_baby_meal", new { id = porridge, foods = In(egg), notes = "Warm" });
        await AskedAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = Array.Empty<int>(), mealIds = new[] { (int)eggs["id"]! } }, "Plan “Brunch” for lunch on 04/05/2031", "“Egg”");
        Assert.Equal(1, await PlannedAsync());
        await helper.ReadAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = new[] { oats }, mealIds = new[] { (int)eggs["id"]! } });

        var scrambled = JsonNode.Parse((await AskedAsync("add_food", new { name = "Scrambled eggs" }, "Add the food “Scrambled eggs”", "“Egg”")).Text)!;
        await helper.ReadAsync("add_food", new { name = "Omelette with egg", madeFrom = new[] { egg } });
        await AskedAsync("change_food", new { id = (int)scrambled["id"]!, name = "Egg on toast" }, "Call “Scrambled eggs” “Egg on toast”", "“Egg”");
        await helper.ReadAsync("change_food", new { id = (int)scrambled["id"]!, everyDays = 3 });

        async Task<(string Asked, string Text)> AskedAsync(string tool, object call, params string[] says)
        {
            var answer = await helper.AskAsync(tool, call);
            Assert.All(says, s => Assert.Contains(s, answer.Asked, StringComparison.OrdinalIgnoreCase));
            return answer;
        }
    }

    /// <summary>For several children, the question names each and what they reacted to, and the yes is to that.</summary>
    [Fact]
    public async Task Solids_for_several_children_name_them_in_what_is_asked()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        async Task<int> EatenAsync(int baby) => (await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(2):yyyy-MM-dd}&baby_id={baby}")).Servings.Count;
        async Task<int> PlannedAsync(int baby) => (await api.GetAsync<ListPlannedMealsResponse>($"plans?first=2031-05-04&last=2031-05-04&baby_id={baby}")).PlannedMeals.Sum(m => m.Items.Count);

        var made = await helper.ReadAsync("log_solids", new { foodIds = new[] { home.Pear }, child = "wren", alsoFor = new[] { "Jay", $"{home.Robin}" } });
        Assert.Equal(["Jay", "Robin"], made["also"]!.AsArray().Select(a => (string)a!["child"]!));
        Assert.Equal((1, 1, 1), (await EatenAsync(1), await EatenAsync(home.Jay), await EatenAsync(home.Robin)));

        var (asked, _) = await helper.AskAsync("log_solids", new { foodIds = new[] { home.Egg }, newFoods = new[] { new { name = "Egg sandwich", allergen = false } }, child = "Wren", alsoFor = new[] { "Jay", "Robin" } });
        Assert.StartsWith("Log “Egg” and “Egg sandwich” for “Wren”, “Jay” and “Robin”. “Jay”: A reaction to “Egg”", asked, StringComparison.Ordinal);
        Assert.Equal((3, 3, 3), (await EatenAsync(1), await EatenAsync(home.Jay), await EatenAsync(home.Robin)));

        (asked, _) = await helper.AskAsync("plan_solids", new { date = "2031-05-04", meal = "Lunch", foodIds = new[] { home.Egg }, mealIds = Array.Empty<int>(), child = "Wren", alsoFor = new[] { "Jay" } });
        Assert.StartsWith("Plan “Egg” for lunch on 04/05/2031 for “Wren” and “Jay”. “Jay”: A reaction to “Egg”", asked, StringComparison.Ordinal);
        Assert.Equal((1, 1, 0), (await PlannedAsync(1), await PlannedAsync(home.Jay), await PlannedAsync(home.Robin)));

        // It can't say yes itself, nor say it of somebody there isn't, or of nobody.
        Assert.Contains("doesn't take alsoIfReacted", (await helper.TryAsync("log_solids", new { foodIds = new[] { home.Egg }, child = "Wren", alsoFor = new[] { "Jay" }, alsoIfReacted = new[] { $"{home.Jay}-{home.Egg}" } })).Text);
        Assert.Contains("list_children", (await helper.TryAsync("log_solids", new { foodIds = new[] { home.Pear }, child = "Wren", alsoFor = new[] { "Sam" } })).Text);
        Assert.Contains("which child", (await helper.TryAsync("log_solids", new { foodIds = new[] { home.Pear }, alsoFor = new[] { "Jay" } })).Text);
        Assert.Equal((3, 3, 3), (await EatenAsync(1), await EatenAsync(home.Jay), await EatenAsync(home.Robin)));
    }

    [Fact]
    public async Task The_same_thing_sent_again_is_logged_once()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var medicine = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 })).Id;
        var egg = (await api.FoodAsync("Egg")).Id;
        var foods = new[] { new { foodId = egg } };
        var past = DateTime.UtcNow.Year - 1;
        string New() => Guid.NewGuid().ToString();
        foreach (var (tool, call) in new (string, object)[]
        {
            ("log_feed", new { formulaMl = 60, clientId = New() }), ("log_nappy", new { wet = "Large", clientId = New() }), ("start_sleep", new { clientId = New() }),
            ("log_sleep", new { start = $"{past}-05-01 10:00", end = $"{past}-05-01 11:00", clientId = New() }), ("log_dose", new { medicineId = medicine, clientId = New() }),
            ("log_measurement", new { weightKg = 6.4, clientId = New() }), ("log_event", new { title = "First laugh", category = "Milestone", clientId = New() }),
            ("log_solids", new { foodIds = new[] { egg }, clientId = New() }), ("log_reaction", new { description = "Hives", severity = "Mild", clientId = New() }),
            ("add_food", new { name = "Pear", clientId = New() }), ("add_baby_meal", new { name = "Brunch", foods, clientId = New() }),
        })
        {
            static string Id(JsonNode of) => ((of["dose"] ?? of["servings"]?[0] ?? of)["id"]!).ToString();
            Assert.Equal(Id(await helper.ReadAsync(tool, call)), Id(await helper.ReadAsync(tool, call)));
        }

        Assert.Single((await api.GetAsync<ListDosesResponse>("doses")).Doses);
        Assert.True((await helper.TryAsync("log_feed", new { formulaMl = 60, clientId = "again" })).Failed);
    }

    [Fact]
    public async Task What_was_eaten_together_is_put_right_by_name_of_any_of_it()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=" + Sydney);
        await using var helper = await ConnectAsync(app);
        using var api = await app.ApiAsync();
        var (pear, ham) = ((await api.FoodAsync("Pear")).Id, (await api.FoodAsync("Ham")).Id);
        var past = $"{DateTime.UtcNow.Year - 1}-05-01 12:00";
        var id = (string)(await helper.ReadAsync("log_solids", new { foodIds = new[] { pear }, notes = "Half", time = past }))["servings"]![0]!["id"]!;
        static IEnumerable<string> Names(JsonNode of) => of["servings"]!.AsArray().Select(s => (string)s!["name"]!).Order();
        var now = await helper.ReadAsync("change_sitting", new { id, addFoodIds = new[] { ham }, newFoods = new[] { new { name = "Kiwi", allergen = false } }, takeOffFoodIds = new[] { pear } });
        Assert.Equal(["Ham", "Kiwi"], Names(now));
        // Only what's given changes.
        Assert.Equal(("Half", "MEAL_OF_DAY_LUNCH"), ((string)now["notes"]!, (string)now["mealOfDay"]!));
        Assert.Null(now["version"]);
        Assert.Contains("wasn't eaten then", (await helper.TryAsync("change_sitting", new { id, takeOffFoodIds = new[] { pear } })).Text);
        Assert.Equal(["Ham", "Kiwi", "Pear"], Names(await helper.ReadAsync("restore_sitting", new { id })));
        Assert.Contains("Deleted", (await helper.TryAsync("delete_sitting", new { id })).Text);
        Assert.Equal(["Ham", "Kiwi", "Pear"], Names(await helper.ReadAsync("restore_sitting", new { id })));
        Assert.Equal(["Ham", "Kiwi", "Pear"], Names(await helper.ReadAsync("get_sitting", new { id })));
    }

    [Fact]
    public async Task How_it_was_measured_is_only_what_was_said()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        var plain = await helper.ReadAsync("log_measurement", new { weightKg = 6.4, lengthCm = 62 });
        Assert.Null(plain["scale"] ?? plain["lengthMethod"] ?? plain["lengthPosture"]);
        var id = (int)plain["id"]!;
        var said = await helper.ReadAsync("change_measurement", new { id, scale = "Hospital", lengthMethod = "Mat", lengthPosture = "Lying" });
        Assert.Equal(("SCALE_KIND_HOSPITAL", "LENGTH_METHOD_MAT", "LENGTH_POSTURE_LYING"), ((string)said["scale"]!, (string)said["lengthMethod"]!, (string)said["lengthPosture"]!));
        // Only what's given changes, and it can be unsaid.
        said = await helper.ReadAsync("change_measurement", new { id, lengthMethod = "NotSaid" });
        Assert.Equal(("SCALE_KIND_HOSPITAL", null), ((string)said["scale"]!, (string?)said["lengthMethod"]));
        Assert.Equal(21.5, (double)(await helper.ReadAsync("log_measurement", new { temperatureC = 37.1, roomTemperatureC = 21.5 }))["roomTemperatureC"]!);
    }

    [Fact]
    public async Task Foods_meals_and_the_plan_are_looked_after()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app);
        var oats = (int)(await helper.ReadAsync("add_food", new { name = "Oats", everyDays = 7 }))["id"]!;
        Assert.True((bool)(await helper.ReadAsync("change_food", new { id = oats, allergen = true }))["allergen"]!);
        var porridge = await helper.ReadAsync("add_baby_meal", new { name = "Porridge", foods = new[] { new { foodId = oats, amount = "2 tbsp" } } });
        var id = (int)porridge["id"]!;
        Assert.Equal("2 tbsp", (string)(await helper.ReadAsync("change_baby_meal", new { id, notes = "Warm" }))["foods"]![0]!["amount"]!);
        var planned = await helper.ReadAsync("plan_solids", new { date = "2031-05-04", meal = "Breakfast", foodIds = Array.Empty<int>(), mealIds = new[] { id } });
        Assert.Equal("Porridge", (string)planned["items"]![0]!["name"]!);
        Assert.Single((await helper.ReadAsync("get_solids_plan", new { from = "2031-05-01", to = "2031-05-07" }))["plannedMeals"]!.AsArray());
        // Again, over what's there: the version is the tool's to know.
        await helper.ReadAsync("plan_solids", new { date = "2031-05-04", meal = "Breakfast", foodIds = new[] { oats }, mealIds = Array.Empty<int>() });

        var eaten = (await helper.ReadAsync("log_solids", new { mealIds = new[] { id }, newFoods = new[] { new { name = "Kiwi", allergen = false } }, meal = "Breakfast" }))["servings"]!.AsArray();
        Assert.Equal(2, eaten.Count);
        var kiwi = eaten.Single(e => (string)e!["name"]! == "Kiwi")!;
        Assert.Equal("Loved it", (string)(await helper.ReadAsync("change_solids", new { id = (string)kiwi["id"]!, notes = "Loved it" }))["notes"]!);
        Assert.Contains((await helper.ReadAsync("list_foods", new { name = "kiw" }))["foods"]!.AsArray(), f => (int)f!["timesGiven"]! == 1);
        Assert.Contains((await helper.ReadAsync("list_allergens"))["allergens"]!.AsArray(), a => (string)a!["name"]! == "Oats");
        Assert.Single((await helper.ReadAsync("list_baby_meals"))["meals"]!.AsArray());
        await helper.AskAsync("delete_baby_meal", new { id });
        await helper.ReadAsync("restore_baby_meal", new { id });
        await helper.ReadAsync("get_food", new { id = oats });
        await helper.ReadAsync("get_baby_meal", new { id });
        await helper.ReadAsync("list_food_kinds");
    }

    [Fact]
    public async Task Every_figure_on_the_pages_can_be_asked_for()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var helper = await ConnectAsync(app, changes: false);
        using var api = await app.ApiAsync();
        foreach (var tool in (string[])["get_vitamin_d", "get_formula_guide", "get_growth", "list_medicines"]) await helper.ReadAsync(tool);
        foreach (var tool in (string[])["get_daily_totals", "get_dose_totals", "get_solids_weeks", "get_room_temperatures"]) await helper.ReadAsync(tool, new { from = "2026-12-01", to = "2026-12-14" });
        await helper.ReadAsync("find_events", new { words = "tooth" });
        // Through Foyer's own tools too.
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        Assert.Contains("Paracetamol", (await helper.TryAsync("search_foyer", new { words = "parac" })).Text);
        Assert.Contains("Vitamin D", (await helper.TryAsync("needs_a_look")).Text);
        // Allowed only to look.
        var (_, text) = await helper.TryAsync("log_feed", new { formulaMl = 60 });
        Assert.DoesNotContain("\"id\"", text);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
    }
}
