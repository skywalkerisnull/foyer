using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Foyer;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Notifications;

namespace Mise.IntegrationTests;

/// <summary>A planned meal cooked on a day before it's eaten (Mise's ADR-0019): the plan, the list, reminders and cooking, over REST.</summary>
[Collection(MiseCollection.Third)]
public class CookAheadApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static int weekOffset;

    // A Saturday, the first day of a week no other test plans in.
    private static DateOnly FreshSaturday() => new DateOnly(2073, 1, 7).AddDays(7 * 3 * Interlocked.Increment(ref weekOffset));
    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Brisbane).DateTime);
    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTimeOffset Local(DateOnly date, int hour, int minute = 0) => new(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(10));
    private static string Unique(string name) => $"{name} {Guid.NewGuid().ToString("N")[..6]}";
    private static string Str(JsonNode? node) => node?.GetValue<string>() ?? "";
    private static DateTimeOffset At(JsonNode? time) => DateTimeOffset.Parse(time!.GetValue<string>(), CultureInfo.InvariantCulture);

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text.Length == 0 ? "{}" : text)!;
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string path, object body) => await ReadAsync(await client.PostAsJsonAsync("/mise/v1/" + path, body, Ct));
    private static async Task<JsonNode> WeekAsync(HttpClient client, DateOnly date) => await ReadAsync(await client.GetAsync($"/mise/v1/weeks/{D(date)}", Ct));
    private static async Task<JsonNode> EntryAsync(HttpClient client, DateOnly date, string id) => (await WeekAsync(client, date))["entries"]!.AsArray().Single(e => Str(e!["id"]) == id)!;
    private static async Task<List<JsonNode>> PrepsAsync(HttpClient client, DateOnly date) => [.. ((await WeekAsync(client, date))["preps"]?.AsArray() ?? []).Select(p => p!)];
    private static async Task<List<string>> ToBuyAsync(HttpClient client, DateOnly week) =>
        [.. ((await ReadAsync(await client.GetAsync($"/mise/v1/weeks/{D(week)}/shopping-list", Ct)))["items"]?.AsArray() ?? []).Select(i => Str(i!["name"]))];

    private static object Fixed(string text, int minutes, int celsius = 0) =>
        new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes }, appliance = celsius > 0 ? "APPLIANCE_OVEN" : "APPLIANCE_UNSPECIFIED", celsius };

    private static object Wait(string text, int best, string name = "") =>
        new { text, timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = best, shortestMinutes = 600, longestMinutes = 2880, waitPlace = "WAIT_PLACE_FRIDGE", partName = name } };

    private static async Task<(string Id, string Title, string Uses)> RecipeAsync(HttpClient parent, string name, params object[] method)
    {
        var (title, uses) = (Unique(name), Unique("zucchini"));
        var made = await PostAsync(parent, "recipes", new { title, servings = 4, ingredients = new object[] { new { name = uses, quantity = 2.0, unit = "" } }, method });
        return (Str(made["id"]), title, uses);
    }

    // 20 minutes' work and 40 in the oven.
    private static Task<(string Id, string Title, string Uses)> QuicheAsync(HttpClient parent) => RecipeAsync(parent, "Quiche", Fixed("Fill the case.", 20), Fixed("Bake.", 40, 200));

    private static async Task<string> PlanAsync(HttpClient parent, DateOnly date, string recipeId, string slot = "MEAL_SLOT_LUNCH", string serveTime = "") =>
        Str((await PostAsync(parent, "meal-entries", new { date = D(date), slot, recipeId, servings = 4, serveTime }))["id"]);

    private static Task<HttpResponseMessage> AheadAsync(HttpClient client, string id, DateOnly? on, string at = "") =>
        client.PostAsJsonAsync($"/mise/v1/meal-entries/{id}:cookAhead", new { date = on is { } d ? D(d) : "", startTime = at }, Ct);

    private static async Task RefusedAsync(HttpResponseMessage response, string why)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(why, System.Text.RegularExpressions.Regex.Unescape(await response.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_week_of_lunches_is_cooked_on_the_day_before_them_and_bought_for_by_then()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        // Eaten from the first day of a week, so cooked in the week before.
        var friday = saturday.AddDays(-1);
        var (recipe, title, uses) = await QuicheAsync(parent);
        var planned = (await PostAsync(parent, "meal-entries:planAcross", new
        {
            recipeId = recipe, servings = 2, cookAhead = new { date = D(friday), startTime = "15:00" }, days = Enumerable.Range(0, 3).Select(i => new { date = D(saturday.AddDays(i)), slot = "MEAL_SLOT_LUNCH" }),
        }))["entries"]!.AsArray();
        Assert.Equal(["MEAL_KIND_RECIPE", "MEAL_KIND_LEFTOVERS", "MEAL_KIND_LEFTOVERS"], planned.Select(e => Str(e!["kind"])));

        var prep = Assert.Single(await PrepsAsync(parent, friday));
        Assert.Equal((title, D(friday), Local(friday, 15), Local(friday, 16), 6), (Str(prep["title"]), Str(prep["date"]), At(prep["startTime"]), At(prep["readyTime"]), prep["servings"]!.GetValue<int>()));
        Assert.Equal(Enumerable.Range(0, 3).Select(i => D(saturday.AddDays(i))), prep["eaten"]!.AsArray().Select(e => Str(e!["date"])));
        Assert.Empty(await PrepsAsync(parent, saturday));
        // It's nobody's meal that day.
        Assert.DoesNotContain((await WeekAsync(parent, friday))["entries"]?.AsArray() ?? [], e => Str(e!["date"]) == D(friday));

        var id = Str(planned[0]!["id"]);
        Assert.Contains(uses, await ToBuyAsync(parent, friday.AddDays(-6)));
        Assert.DoesNotContain(uses, await ToBuyAsync(parent, saturday));
        // The leftovers' age counts from Friday.
        Assert.Equal(D(friday), Str((await EntryAsync(parent, saturday, Str(planned[1]!["id"])))["leftoversCookedDate"]));

        // On the day after all: bought with its own week again.
        Assert.Null((await ReadAsync(await AheadAsync(parent, id, null)))["cookAhead"]);
        Assert.Empty(await PrepsAsync(parent, friday));
        Assert.DoesNotContain(uses, await ToBuyAsync(parent, friday.AddDays(-6)));
        Assert.Contains(uses, await ToBuyAsync(parent, saturday));
    }

    [Fact]
    [Setting("mise.early_steps_at")]
    public async Task The_usual_time_is_the_homes_and_what_cant_be_is_refused_saying_why()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var wednesday = FreshSaturday().AddDays(4);
        var (recipe, _, _) = await QuicheAsync(parent);
        var id = await PlanAsync(parent, wednesday, recipe);

        var set = await ReadAsync(await AheadAsync(parent, id, wednesday.AddDays(-1)));
        Assert.Equal((D(wednesday.AddDays(-1)), "18:00"), (Str(set["cookAhead"]!["date"]), Str(set["cookAhead"]!["startTime"])));

        await RefusedAsync(await AheadAsync(parent, id, wednesday), "Choose a day before the meal's.");
        await RefusedAsync(await AheadAsync(parent, id, wednesday.AddDays(-30)), "cook it for the freezer to go earlier");
        await RefusedAsync(await AheadAsync(parent, id, wednesday.AddDays(-1), "25:00"), "time");
        Assert.Equal(HttpStatusCode.Forbidden, (await AheadAsync(child, id, wednesday.AddDays(-1))).StatusCode);

        var note = Str((await PostAsync(parent, "meal-entries", new { date = D(wednesday), slot = "MEAL_SLOT_DINNER", kind = "MEAL_KIND_NOTE", note = "Toast" }))["id"]);
        await RefusedAsync(await AheadAsync(parent, note, wednesday.AddDays(-1)), "nothing to cook");
    }

    [Fact]
    public async Task A_recipe_with_an_overnight_wait_and_a_part_moved_by_hand_is_cooked_once_on_the_day_chosen()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var thursday = FreshSaturday().AddDays(5);
        // Baked, then overnight in the fridge: how a quiche for tomorrow used to be written.
        var (recipe, title, _) = await RecipeAsync(parent, "Overnight quiche", Fixed("Fill the case.", 20), Fixed("Bake.", 40, 200), Wait("Overnight in the fridge.", 900, "Bake the quiche"), new { text = "Cut it up." });
        var id = await PlanAsync(parent, thursday, recipe);
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{id}/parts/1:move", new { date = D(thursday.AddDays(-1)), time = "09:30" }, Ct));
        Assert.Single((await EntryAsync(parent, thursday, id))["parts"]!.AsArray());

        await ReadAsync(await AheadAsync(parent, id, thursday.AddDays(-2), "14:00"));
        var week = await WeekAsync(parent, thursday);
        var prep = Assert.Single(week["preps"]!.AsArray());
        Assert.Equal((Local(thursday.AddDays(-2), 14), Local(thursday.AddDays(-2), 15)), (At(prep!["startTime"]), At(prep["readyTime"])));
        Assert.DoesNotContain(week["earlyParts"]?.AsArray() ?? [], p => Str(p!["mealTitle"]) == title);
        Assert.Empty((await EntryAsync(parent, thursday, id))["parts"]?.AsArray() ?? []);
    }

    [Fact]
    public async Task A_dough_works_back_from_the_time_its_cooked_ahead()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var friday = FreshSaturday().AddDays(6);
        var (recipe, title, _) = await RecipeAsync(parent, "Loaf", Fixed("Mix.", 30), Wait("In the fridge.", 1440, "Make the dough"), Fixed("Shape.", 20), Fixed("Bake.", 40, 230));
        var id = await PlanAsync(parent, friday, recipe);
        await ReadAsync(await AheadAsync(parent, id, friday.AddDays(-1), "16:00"));

        // Baked on Thursday, so the dough is for then: on Wednesday, not Thursday.
        var week = await WeekAsync(parent, friday);
        Assert.Equal(Local(friday.AddDays(-1), 16), At(Assert.Single(week["preps"]!.AsArray())!["startTime"]));
        var dough = Assert.Single(week["earlyParts"]!.AsArray(), p => Str(p!["mealTitle"]) == title);
        Assert.Equal(D(friday.AddDays(-2)), Str(dough!["date"]));
    }

    [Fact]
    public async Task Moved_it_keeps_its_day_while_that_will_do_and_skipped_or_removed_it_goes_with_the_meal()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (recipe, _, _) = await QuicheAsync(parent);
        var id = await PlanAsync(parent, saturday.AddDays(3), recipe);
        await ReadAsync(await AheadAsync(parent, id, saturday.AddDays(1), "10:00"));
        Task<JsonNode> MoveAsync(int day) => PostAsync(parent, $"meal-entries/{id}:move", new { date = D(saturday.AddDays(day)), slot = "MEAL_SLOT_LUNCH" });

        await MoveAsync(4);
        Assert.Equal(D(saturday.AddDays(1)), Str(Assert.Single(await PrepsAsync(parent, saturday))["date"]));
        await MoveAsync(1);
        Assert.Equal(Local(saturday, 10), At(Assert.Single(await PrepsAsync(parent, saturday))["startTime"]));

        await PostAsync(parent, $"meal-entries/{id}:skip", new { });
        Assert.Empty(await PrepsAsync(parent, saturday));
    }

    [Fact]
    public async Task Two_things_wanting_the_oven_at_different_heats_are_warned_of_the_days_own_dinner_too()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (sunday, monday) = (saturday.AddDays(1), saturday.AddDays(2));
        var (quiche, quicheTitle, _) = await QuicheAsync(parent);
        var (bake, bakeTitle, _) = await RecipeAsync(parent, "Potato bake", Fixed("Slice.", 10), Fixed("Bake.", 60, 180));
        var ahead = await PlanAsync(parent, monday, quiche);
        await ReadAsync(await AheadAsync(parent, ahead, sunday, "16:00"));
        async Task<JsonArray> ClashesAsync() => (await WeekAsync(parent, saturday))["prepClashes"]?.AsArray() ?? [];

        var dinner = await PlanAsync(parent, sunday, bake, "MEAL_SLOT_DINNER");
        // Nobody has said when dinner is, so nothing can be said of the oven.
        Assert.Empty(await ClashesAsync());
        await PostAsync(parent, $"meal-entries/{dinner}:serveTime", new { serveTime = "17:20" });
        var clash = Assert.Single(await ClashesAsync());
        Assert.Equal(D(sunday), Str(clash!["date"]));
        foreach (var said in new[] { quicheTitle, bakeTitle, "200 °C", "180 °C", "4:20 pm" }) Assert.Contains(said, Str(clash["message"]), StringComparison.Ordinal);

        await PostAsync(parent, $"meal-entries/{dinner}:serveTime", new { serveTime = "20:00" });
        Assert.Empty(await ClashesAsync());

        // Two cooked ahead together.
        var slice = await PlanAsync(parent, monday, bake, "MEAL_SLOT_SNACKS");
        await ReadAsync(await AheadAsync(parent, slice, sunday, "16:00"));
        Assert.Single(await ClashesAsync());
        Assert.Equal(2, (await PrepsAsync(parent, saturday)).Count);
    }

    [Fact]
    public async Task Cooked_today_for_tomorrow_its_ready_to_eat_and_the_leftovers_count_from_today()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (recipe, _, _) = await QuicheAsync(parent);
        var (tomorrow, after) = (Today.AddDays(1), Today.AddDays(2));
        var id = await PlanAsync(parent, tomorrow, recipe, "MEAL_SLOT_SUPPER");
        var later = Str((await PostAsync(parent, "meal-entries", new { date = D(after), slot = "MEAL_SLOT_SUPPER", kind = "MEAL_KIND_LEFTOVERS", leftoversOfEntryId = id, servings = 2 }))["id"]);
        await ReadAsync(await AheadAsync(parent, id, Today, "23:00"));

        var session = await PostAsync(parent, "cook-sessions", new { mealEntryId = id });
        Assert.True(session["cookedAhead"]!.GetValue<bool>());
        for (var n = 1; n <= 2; n++) await PostAsync(parent, $"cook-sessions/{session["id"]}/steps/{n}:complete", new { });
        await PostAsync(parent, $"cook-sessions/{session["id"]}:finish", new { markCooked = true });

        var meal = await EntryAsync(parent, tomorrow, id);
        Assert.True(meal["cooked"]!.GetValue<bool>());
        Assert.Equal(D(Today), Str(meal["cookAhead"]!["date"]));
        // Shown as one of the batch's days, it's still leftovers here.
        var left = await EntryAsync(parent, after, later);
        Assert.Equal((D(Today), true, "MEAL_KIND_LEFTOVERS"), (Str(left["leftoversCookedDate"]), left["leftoversMade"]!.GetValue<bool>(), Str(left["kind"])));
        Assert.StartsWith("Leftovers: ", Str(left["recipeTitle"]), StringComparison.Ordinal);
        Assert.True(Assert.Single(await PrepsAsync(parent, Today), p => Str(p["entryId"]) == id)["cooked"]!.GetValue<bool>());
        await ReadAsync(await parent.DeleteAsync($"/mise/v1/meal-entries/{later}", Ct));
        await ReadAsync(await parent.DeleteAsync($"/mise/v1/meal-entries/{id}", Ct));
    }

    [Fact]
    public async Task Started_now_with_the_oven_first_it_waits_for_the_oven_as_any_cook_does()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (recipe, _, _) = await RecipeAsync(parent, "Frittata", Fixed("Bake.", 40, 200), Wait("Overnight in the fridge.", 900, "Bake it"), new { text = "Cut it up." });
        var id = await PlanAsync(parent, Today.AddDays(1), recipe, "MEAL_SLOT_SUPPER");
        await ReadAsync(await AheadAsync(parent, id, Today, "23:00"));

        var plan = (await PostAsync(parent, "cook-sessions", new { mealEntryId = id, startTime = DateTimeOffset.UtcNow.ToString("O") }))["plan"]!;
        var (start, oven) = (At(plan["startTime"]), plan["heat"]!.AsArray()[0]!);
        Assert.Empty(plan["parts"]?.AsArray() ?? []);
        Assert.Equal(start, At(oven["time"]));
        Assert.Equal(start.AddMinutes(oven["heatMinutes"]!.GetValue<int>()), At(plan["steps"]![0]!["startTime"]));
        Assert.Equal(start.AddMinutes(oven["heatMinutes"]!.GetValue<int>() + 40), At(plan["serveTime"]));
        await ReadAsync(await parent.DeleteAsync($"/mise/v1/meal-entries/{id}", Ct));
    }

    [Fact]
    public async Task Start_by_is_said_on_the_day_its_cooked_and_not_again_when_its_eaten()
    {
        var cook = await fixture.ApiClientAsync("parent", Unique("Maeve").Replace(' ', '-'));
        var person = Str((await PostAsync(cook, "people:claim", new { }))["id"]);
        await ReadAsync(await cook.GetAsync("/v1/assistants", Ct));
        var phone = "https://fcm.googleapis.com/fcm/send/" + Guid.NewGuid().ToString("N");
        await ReadAsync(await cook.PostAsJsonAsync("/v1/push-devices", new
        {
            endpoint = phone, p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
        }, Ct));
        var (recipe, title, _) = await QuicheAsync(cook);
        var monday = FreshSaturday().AddDays(2);
        var id = await PlanAsync(cook, monday, recipe, serveTime: "12:30");
        await PostAsync(cook, $"meal-entries/{id}:cooks", new { personIds = new[] { person } });
        await ReadAsync(await AheadAsync(cook, id, monday.AddDays(-1), "15:00"));
        async Task<int> ToldAsync(DateTimeOffset now)
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<NotificationScheduler>().RunOnceAsync(now, Ct);
            return fixture.Pushes.To(phone).Count(n => (n.Title + n.Body).Contains(title, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Equal(1, await ToldAsync(Local(monday.AddDays(-1), 14, 45)));
        Assert.Equal(2, await ToldAsync(Local(monday.AddDays(-1), 15)));
        Assert.Equal("Fill the case. For tomorrow's lunch, ready about 4:00 pm.", fixture.Pushes.To(phone)[^1].Body);
        // Cooked on its day it would be said at 11:15 and 11:30.
        Assert.Equal(2, await ToldAsync(Local(monday, 11, 15)));
        Assert.Equal(2, await ToldAsync(Local(monday, 11, 30)));
    }
}
