using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Notifications;

namespace Mise.IntegrationTests;

/// <summary>Recipes that take several days (Mise's ADR-0011): their parts on the plan, the shopping list, reminders and cooking, over REST.</summary>
[Collection(MiseCollection.Third)]
public class MultiDayApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static int weekOffset;

    // A Saturday, the first day of a week no other test plans in.
    private static DateOnly FreshSaturday() => new DateOnly(2071, 1, 3).AddDays(7 * 3 * Interlocked.Increment(ref weekOffset));

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Brisbane).DateTime);

    private static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Local(DateOnly date, int hour, int minute) => new(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(10));

    private static string Unique(string name) => $"{name} {Guid.NewGuid().ToString("N")[..6]}";

    private static DateTimeOffset At(JsonNode? time) => DateTimeOffset.Parse(time!.GetValue<string>(), CultureInfo.InvariantCulture);

    private static string Str(JsonNode? node) => node?.GetValue<string>() ?? "";

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text.Length == 0 ? "{}" : text)!;
    }

    private static object Fixed(string text, int minutes) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes } };

    private static object Wait(string text, int best, int shortest = 0, int longest = 0, string name = "", string place = "WAIT_PLACE_FRIDGE") =>
        new { text, timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = best, shortestMinutes = shortest, longestMinutes = longest, waitPlace = place, partName = name } };

    /// <summary>90 minutes' work, 2 to 3 days in the fridge, then 2 hours 40.</summary>
    private static async Task<(string Id, string Title)> PizzaAsync(HttpClient parent)
    {
        var title = Unique("Pizza");
        var created = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title, servings = 4,
            ingredients = new object[] { new { name = "bakers flour", quantity = 500.0, unit = "g" }, new { name = "dry yeast", quantity = 3.0, unit = "g" }, new { name = "mozzarella", quantity = 250.0, unit = "g" } },
            method = new[]
            {
                Fixed("Mix the {bakers flour} and {dry yeast} with water.", 20), Fixed("Knead it, then leave it to rise.", 70),
                Wait("Divide into balls and refrigerate.", 3 * 1440, 2 * 1440, 0, "Make the dough"),
                Fixed("Take the dough out.", 120), Fixed("Shape it and top with the mozzarella.", 30), Fixed("Bake.", 10),
            },
        }, Ct));
        return (created["id"]!.GetValue<string>(), title);
    }

    private static async Task<JsonNode> PlanAsync(HttpClient parent, DateOnly date, string recipeId, string serveTime = "18:30") =>
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = Text(date), slot = "MEAL_SLOT_DINNER", recipeId, servings = 4, serveTime }, Ct));

    private static async Task<JsonNode> WeekAsync(HttpClient client, DateOnly date) => await ReadAsync(await client.GetAsync($"/mise/v1/weeks/{Text(date)}", Ct));

    private static async Task<List<JsonNode>> EarlyAsync(HttpClient client, DateOnly date, string title) =>
        [.. ((await WeekAsync(client, date))["earlyParts"]?.AsArray() ?? []).Where(p => Str(p!["mealTitle"]) == title).Select(p => p!)];

    private static async Task<JsonNode> EntryAsync(HttpClient client, DateOnly date, string id) =>
        (await WeekAsync(client, date))["entries"]!.AsArray().Single(e => e!["id"]!.GetValue<string>() == id)!;

    [Fact]
    public async Task A_long_wait_is_kept_as_given_and_silly_ones_are_refused()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (id, _) = await PizzaAsync(parent);
        var timing = (await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{id}", Ct)))["method"]![2]!["timing"]!;
        Assert.Equal(["STEP_TIMING_KIND_LONG_WAIT", "WAIT_PLACE_FRIDGE", "Make the dough"], new[] { Str(timing["kind"]), Str(timing["waitPlace"]), Str(timing["partName"]) });
        Assert.Equal([4320, 2880, 4320], new[] { timing["waitMinutes"]!.GetValue<int>(), timing["shortestMinutes"]!.GetValue<int>(), timing["longestMinutes"]!.GetValue<int>() });

        foreach (var wait in new[] { Wait("Chill it.", 0), Wait("Chill it.", 30), Wait("Chill it.", 1440, 2880), Wait("Chill it.", 2880, 0, 1440), Wait("Chill it.", 30 * 1440) })
        {
            var refused = await parent.PostAsJsonAsync("/mise/v1/recipes", new { title = "Slow", servings = 4, method = new[] { wait, Fixed("Eat.", 1) } }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
    }

    [Fact]
    public async Task A_part_done_days_ahead_is_on_its_own_day_in_whichever_week_that_is()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (recipe, title) = await PizzaAsync(parent);
        var meal = await PlanAsync(parent, saturday, recipe);

        // Eaten on the first day of a week: the dough's in the week before. 3 days before 15:50 is 15:50; at 6 pm there's 2 days 21 hours 50.
        Assert.Empty(await EarlyAsync(parent, saturday, title));
        var part = Assert.Single(await EarlyAsync(parent, saturday.AddDays(-1), title));
        Assert.Equal(Text(saturday.AddDays(-3)), Str(part["date"]));
        Assert.Equal(Local(saturday.AddDays(-3), 18, 0), At(part["startTime"]));
        Assert.Equal(90, part["minutes"]!.GetValue<int>());
        Assert.StartsWith("Make the dough for ", Str(part["title"]));
        Assert.Equal(Text(saturday), Str(part["mealDate"]));
        Assert.Equal(Str(part["startTime"]), Str(Assert.Single((await EntryAsync(parent, saturday, Str(meal["id"])))["parts"]!.AsArray())!["startTime"]));

        // It goes with the meal, and comes off with it.
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}:move", new { date = Text(saturday.AddDays(5)), slot = "MEAL_SLOT_DINNER" }, Ct));
        Assert.Equal(Text(saturday.AddDays(2)), Str(Assert.Single(await EarlyAsync(parent, saturday, title))["date"]));
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}:skip", new { }, Ct));
        Assert.Empty(await EarlyAsync(parent, saturday, title));
    }

    [Fact]
    public async Task A_part_moves_by_hand_within_its_wait_and_goes_with_its_meal()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var thursday = FreshSaturday().AddDays(5);
        var (recipe, title) = await PizzaAsync(parent);
        var id = Str((await PlanAsync(parent, thursday, recipe))["id"]);
        Task<HttpResponseMessage> MoveAsync(DateOnly? day, string time) => child.PostAsJsonAsync($"/mise/v1/meal-entries/{id}/parts/1:move", new { date = day is { } d ? Text(d) : "", time }, Ct);

        var moved = await ReadAsync(await MoveAsync(thursday.AddDays(-2), "10:15"));
        var part = moved["parts"]![0]!;
        Assert.Equal(Local(thursday.AddDays(-2), 10, 15), At(part["startTime"]));
        Assert.True(part["moved"]!.GetValue<bool>());

        // Less than 2 days before the last part, or more than 3.
        foreach (var (day, time) in new[] { (thursday.AddDays(-1), "10:15"), (thursday.AddDays(-3), "09:00") })
        {
            var refused = await MoveAsync(day, time);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("To be ready in time", await refused.Content.ReadAsStringAsync(Ct));
        }

        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:move", new { date = Text(thursday.AddDays(1)), slot = "MEAL_SLOT_DINNER" }, Ct));
        Assert.Equal(Local(thursday.AddDays(-1), 10, 15), At(Assert.Single(await EarlyAsync(parent, thursday, title))["startTime"]));

        Assert.Equal(Local(thursday.AddDays(-2), 18, 0), At((await ReadAsync(await MoveAsync(null, "")))["parts"]![0]!["startTime"]));
        Assert.Equal(HttpStatusCode.NotFound, (await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{id}/parts/2:move", new { date = "", time = "" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Planned_too_late_it_says_the_soonest_it_could_be_and_a_part_done_already_is_enough()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (recipe, title) = await PizzaAsync(parent);
        var meal = await PlanAsync(parent, Today.AddDays(1), recipe, "23:00");
        Assert.True(meal["parts"]![0]!["late"]!.GetValue<bool>());
        Assert.Equal(Text(Today), Str(meal["parts"]![0]!["date"]));
        Assert.True(string.CompareOrdinal(Str(meal["readyFrom"]), Text(Today.AddDays(1))) > 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}/parts/1:move", new { date = Text(Today), time = "20:00" }, Ct)).StatusCode);

        // It was made two days ago.
        var done = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}/parts/1:done", new { done = true, doneTime = DateTimeOffset.UtcNow.AddDays(-2).ToString("O") }, Ct));
        Assert.Equal("", Str(done["readyFrom"]));
        Assert.NotNull(done["parts"]![0]!["doneTime"]);
        var undone = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}/parts/1:done", new { done = false }, Ct));
        Assert.NotEqual("", Str(undone["readyFrom"]));
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}/parts/1:done", new { done = true, doneTime = DateTimeOffset.UtcNow.AddHours(2).ToString("O") }, Ct)).StatusCode);
        await ReadAsync(await parent.DeleteAsync($"/mise/v1/meal-entries/{meal["id"]}", Ct));
        Assert.DoesNotContain(await EarlyAsync(parent, Today, title), _ => true);
    }

    [Fact]
    public async Task What_the_first_part_uses_is_on_the_list_of_the_week_its_in()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (recipe, title) = await PizzaAsync(parent);
        var id = Str((await PlanAsync(parent, saturday, recipe))["id"]);
        async Task<(List<(string Name, string By)> Items, JsonNode Meal)> ListAsync(DateOnly date)
        {
            var list = await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{Text(date)}/shopping-list", Ct));
            return ([.. (list["items"]?.AsArray() ?? []).Where(i => i!["recipeTitles"]!.AsArray().Any(t => Str(t) == title)).Select(i => (Str(i!["name"]), Str(i!["neededBy"])))],
                Assert.Single(list["meals"]!.AsArray(), m => Str(m!["entry"]!["id"]) == id)!);
        }

        var before = await ListAsync(saturday.AddDays(-7));
        var wednesday = Text(saturday.AddDays(-3));
        Assert.Equal([("bakers flour", wednesday), ("dry yeast", wednesday)], before.Items);
        Assert.True(before.Meal["earlyPartOnly"]!.GetValue<bool>());
        var own = await ListAsync(saturday);
        Assert.Equal([("mozzarella", "")], own.Items);
        Assert.False(own.Meal["earlyPartOnly"]?.GetValue<bool>() ?? false);

        // All in one week: one list, saying what's needed first.
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:move", new { date = Text(saturday.AddDays(5)), slot = "MEAL_SLOT_DINNER" }, Ct));
        var monday = Text(saturday.AddDays(2));
        Assert.Equal([("bakers flour", monday), ("dry yeast", monday), ("mozzarella", "")], (await ListAsync(saturday)).Items);
    }

    [Fact]
    public async Task Cooking_rests_between_parts_and_carries_on_with_its_ticks()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (recipe, _) = await PizzaAsync(parent);
        var date = Today.AddDays(3);
        var id = Str((await PlanAsync(parent, date, recipe, "23:00"))["id"]);
        var session = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/cook-sessions", new { mealEntryId = id }, Ct));
        var url = $"/mise/v1/cook-sessions/{session["id"]}";
        Assert.False(session["resting"]?.GetValue<bool>() ?? false);
        Assert.Equal("Mix the 500 g bakers flour and 3 g dry yeast with water.", Str(session["plan"]!["steps"]![0]!["text"]));
        Assert.Equal(Local(date, 23, 0), At(session["plan"]!["serveTime"]));
        Assert.Equal([1, 1, 1, 2, 2, 2], session["plan"]!["steps"]!.AsArray().Select(s => s!["part"]!.GetValue<int>()));
        // It can't be said to be done on the plan while it's being cooked.
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{id}/parts/1:done", new { done = true }, Ct)).StatusCode);

        await ReadAsync(await parent.PostAsJsonAsync($"{url}/ingredients/0:tick", new { ticked = true }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync($"{url}/timers:start", new { stepNumber = 1 }, Ct));
        var rested = await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/3:complete", new { }, Ct));
        Assert.True(rested["resting"]!.GetValue<bool>());
        Assert.All(rested["plan"]!["steps"]!.AsArray().Take(3), s => Assert.NotNull(s!["doneTime"]));
        Assert.DoesNotContain(rested["timers"]?.AsArray() ?? [], t => Str(t!["state"]) == "COOK_TIMER_STATE_RUNNING");
        Assert.NotNull((await EntryAsync(parent, date, id))["parts"]![0]!["doneTime"]);
        Assert.Contains((await ReadAsync(await parent.GetAsync("/mise/v1/cook-sessions", Ct)))["sessions"]!.AsArray(), s => Str(s!["id"]) == Str(session["id"]));

        // It's eaten an hour sooner: so is the last part.
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:serveTime", new { serveTime = "22:00" }, Ct));
        Assert.Equal(Local(date, 22, 0), At((await ReadAsync(await parent.GetAsync(url, Ct)))["plan"]!["serveTime"]));

        var back = await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/4:claim", new { }, Ct));
        Assert.False(back["resting"]?.GetValue<bool>() ?? false);
        Assert.Equal([0], back["tickedIngredients"]!.AsArray().Select(i => i!.GetValue<int>()));

        // Not finished after all.
        await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/3:complete", new { reopen = true }, Ct));
        Assert.Null((await EntryAsync(parent, date, id))["parts"]![0]!["doneTime"]);
        // Ticked off with no connection five hours ago and only sent now: it's been waiting since then.
        var then = DateTimeOffset.UtcNow.AddHours(-5);
        await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/3:complete", new { doneTime = then.ToString("O") }, Ct));
        Assert.InRange(At((await EntryAsync(parent, date, id))["parts"]![0]!["doneTime"]) - then, TimeSpan.FromSeconds(-1), TimeSpan.FromSeconds(1));
        await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/4:release", new { }, Ct));

        // Taken off the plan, there's nothing to carry on with.
        await ReadAsync(await parent.DeleteAsync($"/mise/v1/meal-entries/{id}", Ct));
        Assert.Equal("COOK_SESSION_STATE_FINISHED", Str((await ReadAsync(await parent.GetAsync(url, Ct)))["state"]));
    }

    [Fact]
    public async Task The_last_part_can_be_started_without_the_first_having_been_said_done()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (recipe, _) = await PizzaAsync(parent);
        var id = Str((await PlanAsync(parent, Today, recipe, "23:30"))["id"]);

        // Nobody said, but it's today: the dough must have been made.
        var session = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/cook-sessions", new { mealEntryId = id, serveTime = Local(Today, 23, 30).ToString("O") }, Ct));
        var steps = session["plan"]!["steps"]!.AsArray();
        Assert.All(steps.Take(3), s => Assert.NotNull(s!["doneTime"]));
        Assert.All(steps.Skip(3), s => Assert.Null(s!["doneTime"]));
        Assert.Equal(Local(Today, 20, 50), At(steps[3]!["startTime"]));
        Assert.Null(session["plan"]!["readyTime"]);
        Assert.NotNull((await EntryAsync(parent, Today, id))["parts"]![0]!["doneTime"]);
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/cook-sessions/{session["id"]}:finish", new { }, Ct));
        await ReadAsync(await parent.DeleteAsync($"/mise/v1/meal-entries/{id}", Ct));

        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, startPart = 3 }, Ct)).StatusCode);
    }

    private async Task<(HttpClient Client, string Person, string Phone)> ListenerAsync(string name)
    {
        var client = await fixture.ApiClientAsync("parent", Unique(name).Replace(' ', '-'));
        var person = Str((await ReadAsync(await client.PostAsJsonAsync("/mise/v1/people:claim", new { }, Ct)))["id"]);
        await ReadAsync(await client.GetAsync("/v1/assistants", Ct));
        var endpoint = "https://fcm.googleapis.com/fcm/send/" + Guid.NewGuid().ToString("N");
        await ReadAsync(await client.PostAsJsonAsync("/v1/push-devices", new
        {
            endpoint, p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
        }, Ct));
        return (client, person, endpoint);
    }

    private async Task RunAsync(DateTimeOffset now, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? on = null)
    {
        await using var scope = (on ?? fixture.Factory).Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotificationScheduler>().RunOnceAsync(now, Ct);
    }

    private IReadOnlyList<Notice> To(string phone, string title) => [.. fixture.Pushes.To(phone).Where(n => n.Title.Contains(title, StringComparison.OrdinalIgnoreCase))];

    [Fact]
    [Setting("mise.early_steps_at")]
    [Setting("mise.early_steps_ahead")]
    [Setting("mise.early_steps_worth")]
    public async Task Each_part_is_reminded_of_once_at_the_cooks_own_time_and_the_last_is_the_usual_start_by()
    {
        await using var home = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Mise:EarlyStepsWorth", "10800"));
        var (cook, person, phone) = await ListenerAsync("Odile");
        var (_, _, otherPhone) = await ListenerAsync("Remy");
        await ReadAsync(await cook.PutAsJsonAsync("/v1/people/me/settings/mise.early_steps_at", new { value = "19:00" }, Ct));
        await ReadAsync(await cook.PutAsJsonAsync("/v1/people/me/settings/mise.early_steps_ahead", new { value = "45" }, Ct));
        var (recipe, title) = await PizzaAsync(cook);
        var saturday = FreshSaturday();
        var id = Str((await PlanAsync(cook, saturday, recipe))["id"]);
        await ReadAsync(await cook.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:cooks", new { personIds = new[] { person } }, Ct));
        var wednesday = saturday.AddDays(-3);

        await RunAsync(Local(wednesday, 18, 14));
        Assert.Empty(To(phone, title));
        await RunAsync(Local(wednesday, 18, 15));
        await RunAsync(Local(wednesday, 18, 45));
        await RunAsync(Local(wednesday, 19, 0));
        var told = Assert.Single(To(phone, title));
        Assert.Equal($"Make the dough for Saturday's {char.ToLowerInvariant(title[0])}{title[1..]}", told.Title);
        Assert.Contains("7:00 pm", told.Body);
        Assert.Contains("2 to 3 days in the fridge", told.Body);
        Assert.Empty(To(otherPhone, title));

        // Moved a day on, it's told of again then; 2 hours 30 late is worth sending only to a home that says so.
        await ReadAsync(await cook.PostAsJsonAsync($"/mise/v1/meal-entries/{id}/parts/1:move", new { date = Text(wednesday.AddDays(1)), time = "09:00" }, Ct));
        await RunAsync(Local(wednesday.AddDays(1), 11, 30));
        Assert.Single(To(phone, title));
        await RunAsync(Local(wednesday.AddDays(1), 11, 30), home);
        Assert.Equal(2, To(phone, title).Count);

        // The day itself: when to take the dough out, not when to have made it.
        await RunAsync(Local(saturday, 15, 50));
        var start = Assert.Single(To(phone, title), n => n.Title.StartsWith("Time to start", StringComparison.Ordinal));
        Assert.StartsWith("Take the dough out.", start.Body);
    }

    [Fact]
    public async Task A_part_thats_done_isnt_reminded_of_and_its_notice_goes()
    {
        var (cook, person, phone) = await ListenerAsync("Thea");
        var (recipe, title) = await PizzaAsync(cook);
        var saturday = FreshSaturday();
        var id = Str((await PlanAsync(cook, saturday, recipe))["id"]);
        await ReadAsync(await cook.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:cooks", new { personIds = new[] { person } }, Ct));
        async Task<bool> ListedAsync() => ((await ReadAsync(await cook.GetAsync("/v1/attention", Ct)))["items"]?.AsArray() ?? []).Any(i => Str(i!["title"]).Contains(title, StringComparison.OrdinalIgnoreCase));

        await RunAsync(Local(saturday.AddDays(-3), 17, 30));
        Assert.Single(To(phone, title));
        await ReadAsync(await cook.PostAsJsonAsync($"/mise/v1/meal-entries/{id}/parts/1:done", new { done = true }, Ct));
        Assert.False(await ListedAsync());
        await RunAsync(Local(saturday.AddDays(-2), 17, 30));
        Assert.Single(To(phone, title));
    }

    private static object[] Loaf(bool waits) =>
    [
        Fixed("Mix the flour and water.", 10), Fixed("Rest.", 20), Fixed("Knead.", 10), Fixed("Leave it to rise.", 60), new { text = "Divide into balls.", timing = new { kind = "STEP_TIMING_KIND_NONE" } },
        waits ? Wait("Into the fridge.", 3 * 1440, 2 * 1440, 0, "Make the dough") : new { text = "Into the fridge.", timing = new { kind = "STEP_TIMING_KIND_NONE" } },
        Fixed("Take the balls out.", 120), Fixed("Shape them.", 20), Fixed("Bake.", 10),
    ];

    private static object LoafRecipe(string title, bool waits) =>
        new { title, servings = 4, ingredients = new object[] { new { name = "flour", quantity = 500.0, unit = "g" } }, method = Loaf(waits) };

    /// <summary>Started from the recipe for this evening, with four steps done and the fourth's timer going; then the recipe's sixth step becomes a wait of 2 to 3 days.</summary>
    private async Task<(string Url, string Timer, string Title, string Recipe)> MidCookChangeAsync(HttpClient cook, bool startNow = false)
    {
        var title = Unique("Loaf");
        var recipe = Str((await ReadAsync(await cook.PostAsJsonAsync("/mise/v1/recipes", LoafRecipe(title, waits: false), Ct)))["id"]);
        var serve = DateTimeOffset.UtcNow.AddHours(1);
        var session = await ReadAsync(await cook.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, serveTime = startNow ? null : serve.ToString("O") }, Ct));
        var url = $"/mise/v1/cook-sessions/{session["id"]}";
        await ReadAsync(await cook.PostAsJsonAsync($"{url}/ingredients/0:tick", new { ticked = true }, Ct));
        var timing = await ReadAsync(await cook.PostAsJsonAsync($"{url}/timers:start", new { stepNumber = 4 }, Ct));
        for (var n = 1; n <= 4; n++) await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/{n}:complete", new { }, Ct));
        await ReadAsync(await cook.PutAsJsonAsync($"/mise/v1/recipes/{recipe}", LoafRecipe(title, waits: true), Ct));
        return (url, Str(timing["timers"]![0]!["endTime"]), title, recipe);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_recipe_given_a_wait_while_its_being_cooked_carries_on_and_rests_for_days(bool startNow)
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (url, timer, _, _) = await MidCookChangeAsync(parent, startNow);

        var changed = await ReadAsync(await parent.GetAsync(url, Ct));
        var steps = changed["plan"]!["steps"]!.AsArray();
        Assert.Equal(Enumerable.Range(1, 9), steps.Select(s => s!["number"]!.GetValue<int>()));
        Assert.Equal([1, 2, 3, 4], steps.Where(s => s!["doneTime"] is not null).Select(s => s!["number"]!.GetValue<int>()));
        Assert.Equal([0], changed["tickedIngredients"]!.AsArray().Select(i => i!.GetValue<int>()));
        var going = Assert.Single(changed["timers"]!.AsArray());
        Assert.Equal(("COOK_TIMER_STATE_RUNNING", timer), (Str(going!["state"]), Str(going["endTime"])));
        Assert.False(changed["resting"]?.GetValue<bool>() ?? false);
        Assert.Null(changed["plan"]!["readyTime"]);

        await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/5:complete", new { }, Ct));
        var rested = await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/6:complete", new { }, Ct));
        var now = DateTimeOffset.UtcNow;
        Assert.True(rested["resting"]!.GetValue<bool>());
        Assert.Null(rested["plan"]!["readyTime"]);
        var next = At(rested["plan"]!["parts"]!.AsArray()[1]!["startTime"]);
        Assert.InRange(next - now, TimeSpan.FromDays(2) - TimeSpan.FromMinutes(1), TimeSpan.FromDays(3) + TimeSpan.FromMinutes(1));
        Assert.Equal(next, At(rested["plan"]!["steps"]![5]!["waitEndTime"]));
        Assert.Equal(next, At(rested["plan"]!["steps"]![6]!["startTime"]));
        // It stays put, whenever it's looked at: a day on, it's a day nearer.
        await AgeAsync(url, TimeSpan.FromDays(1));
        Assert.Equal(next.AddDays(-1), At((await ReadAsync(await parent.GetAsync(url, Ct)))["plan"]!["parts"]!.AsArray()[1]!["startTime"]));
        await ReadAsync(await parent.PostAsJsonAsync($"{url}:finish", new { }, Ct));
    }

    /// <summary>As if everything had happened that much earlier.</summary>
    private async Task AgeAsync(string url, TimeSpan by)
    {
        var id = Guid.Parse(url[(url.LastIndexOf('/') + 1)..]);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Mise.Server.Data.MiseDbContext>();
        await db.CookSessions.Where(s => s.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, x => x.CreatedAt - by).SetProperty(x => x.ServeTime, x => x.ServeTime - by).SetProperty(x => x.StartTime, x => x.StartTime - by), Ct);
        await db.CookSessionSteps.Where(s => s.SessionId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.DoneAt, x => x.DoneAt - by), Ct);
    }

    [Fact]
    public async Task One_resting_stays_listed_until_its_next_part_is_over_however_long_ago_it_was_started()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (url, _, _, _) = await MidCookChangeAsync(parent);
        await ReadAsync(await parent.PostAsJsonAsync($"{url}/steps/6:complete", new { }, Ct));
        async Task<bool> ListedAsync() => ((await ReadAsync(await parent.GetAsync("/mise/v1/cook-sessions", Ct)))["sessions"]?.AsArray() ?? []).Any(s => url.EndsWith(Str(s!["id"]), StringComparison.Ordinal));
        await AgeAsync(url, TimeSpan.FromDays(2));
        Assert.True(await ListedAsync());
        // Nobody came back to it: it isn't there for good.
        await AgeAsync(url, TimeSpan.FromDays(10));
        Assert.False(await ListedAsync());
        await ReadAsync(await parent.PostAsJsonAsync($"{url}:finish", new { }, Ct));
    }

    private static async Task<bool> ListedAsync(HttpClient who, string title) =>
        ((await ReadAsync(await who.GetAsync("/v1/attention", Ct)))["items"]?.AsArray() ?? []).Any(i => Str(i!["title"]).Contains(title, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task A_cook_with_no_meal_is_reminded_of_once_when_its_next_part_starts()
    {
        var (cook, _, phone) = await ListenerAsync("Ines");
        var (helper, _, helpersPhone) = await ListenerAsync("Joel");
        var (_, _, otherPhone) = await ListenerAsync("Kit");
        var (url, _, title, _) = await MidCookChangeAsync(cook);
        await ReadAsync(await helper.PostAsJsonAsync($"{url}/steps/5:claim", new { }, Ct));
        var rested = await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/6:complete", new { }, Ct));
        Assert.True(rested["remindsMe"]!.GetValue<bool>());
        var next = At(rested["plan"]!["parts"]!.AsArray()[1]!["startTime"]);

        await RunAsync(next.AddMinutes(-16));
        Assert.Empty(To(phone, title));
        await RunAsync(next.AddMinutes(-15));
        await RunAsync(next.AddMinutes(-5));
        await RunAsync(next);
        await RunAsync(next.AddMinutes(5));
        var told = Assert.Single(To(phone, title));
        Assert.Contains("Take the balls out.", told.Body);
        Assert.Equal(url.Replace("/v1/cook-sessions", "/cook/sessions", StringComparison.Ordinal), told.Path);
        Assert.Single(To(helpersPhone, title));
        Assert.Empty(To(otherPhone, title));
        Assert.True(await ListedAsync(cook, title));

        // Not done after all: it goes, and once it is there's a new one to come.
        await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/6:complete", new { reopen = true }, Ct));
        Assert.False(await ListedAsync(cook, title));
        await RunAsync(next);
        Assert.Single(To(phone, title));
        await Task.Delay(1100, Ct);
        next = At((await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/6:complete", new { }, Ct)))["plan"]!["parts"]!.AsArray()[1]!["startTime"]);
        await RunAsync(next.AddMinutes(-10));
        Assert.Equal(2, To(phone, title).Count);
        Assert.True(await ListedAsync(cook, title));

        // Carried on with: nothing left to say.
        var on = await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/7:claim", new { }, Ct));
        Assert.False(on["remindsMe"]?.GetValue<bool>() ?? false);
        Assert.False(await ListedAsync(cook, title));
        await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/7:release", new { }, Ct));
        await ReadAsync(await cook.PostAsJsonAsync($"{url}:finish", new { }, Ct));
        await RunAsync(next);
        Assert.Equal(2, To(phone, title).Count);
    }

    [Fact]
    public async Task An_early_part_of_a_cook_with_no_meal_goes_by_early_steps_and_finishing_takes_it_back()
    {
        var (cook, _, phone) = await ListenerAsync("Lena");
        var title = Unique("Sourdough");
        var recipe = Str((await ReadAsync(await cook.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title, servings = 4, method = new[] { Fixed("Feed it.", 10), Wait("Leave it.", 1440, 1080, 1800, "Feed the starter"), Fixed("Mix the dough.", 30), Wait("Prove it.", 1440, 720, 2880, "Mix"), Fixed("Bake.", 45) },
        }, Ct)))["id"]);
        var url = $"/mise/v1/cook-sessions/{(await ReadAsync(await cook.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe }, Ct)))["id"]}";
        var rested = await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/2:complete", new { }, Ct));
        var next = At(rested["plan"]!["parts"]!.AsArray()[1]!["startTime"]);
        await RunAsync(next.AddMinutes(-31));
        Assert.Empty(To(phone, title));
        await RunAsync(next.AddMinutes(-30));
        await RunAsync(next.AddMinutes(30));
        // Left for days it's put off, not told of again.
        await RunAsync(next.AddDays(2));
        await RunAsync(next.AddDays(3));
        Assert.Contains("Mix the dough.", Assert.Single(To(phone, title)).Body);
        Assert.True(await ListedAsync(cook, title));
        await ReadAsync(await cook.PostAsJsonAsync($"{url}:finish", new { }, Ct));
        Assert.False(await ListedAsync(cook, title));
    }

    [Fact]
    public async Task One_with_a_meal_is_reminded_of_by_its_meal_alone_and_nothing_is_promised_with_the_kind_off()
    {
        var (cook, person, phone) = await ListenerAsync("Mina");
        var (recipe, title) = await PizzaAsync(cook);
        var date = Today.AddDays(3);
        var id = Str((await PlanAsync(cook, date, recipe, "23:00"))["id"]);
        await ReadAsync(await cook.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:cooks", new { personIds = new[] { person } }, Ct));
        var url = $"/mise/v1/cook-sessions/{(await ReadAsync(await cook.PostAsJsonAsync("/mise/v1/cook-sessions", new { mealEntryId = id }, Ct)))["id"]}";
        Assert.True((await ReadAsync(await cook.PostAsJsonAsync($"{url}/steps/3:complete", new { }, Ct)))["remindsMe"]!.GetValue<bool>());
        await RunAsync(Local(date, 20, 10));
        Assert.Single(To(phone, title));

        await ReadAsync(await cook.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "mise.start_by", enabled = false } } }, Ct));
        Assert.False((await ReadAsync(await cook.GetAsync(url, Ct)))["remindsMe"]?.GetValue<bool>() ?? false);
        await ReadAsync(await cook.DeleteAsync($"/mise/v1/meal-entries/{id}", Ct));
    }
}
