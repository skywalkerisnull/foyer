using Microsoft.AspNetCore.Hosting;
using Foyer.Tests;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Foyer;
using Mise.Server.Notifications;

namespace Mise.IntegrationTests;

/// <summary>
/// Notifications over REST (<c>/v1/push-devices</c>, <c>/v1/notification-preferences</c>, <c>:cooks</c>) and the scheduler
/// against the real database, with pushes recorded instead of sent (<see cref="RecordingPushTransport"/>).
/// </summary>
[Collection(MiseCollection.First)]
public class NotificationApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static int dayOffset;

    // Each test plans on far-future days of its own, so the real-time scheduler never finds them due.
    private static DateOnly FreshDay() => new DateOnly(2079, 1, 2).AddDays(10 * Interlocked.Increment(ref dayOffset));

    private static DateTimeOffset Local(DateOnly date, int hour, int minute) => new(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(10));

    private static string Unique(string name) => $"{name}{Guid.NewGuid().ToString("N")[..6]}";

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text.Length == 0 ? "{}" : text)!;
    }

    /// <summary>A sign-in of its own, as a parent or child, with the person it's linked to.</summary>
    private async Task<(HttpClient Client, string PersonId)> PersonAsync(string role, string name)
    {
        var client = await fixture.ApiClientAsync(role, Unique(name));
        var me = await ReadAsync(await client.PostAsJsonAsync("/mise/v1/people:claim", new { }, Ct));
        // Signing in makes them one of Foyer's household too, and only they are told. A token alone doesn't; this does.
        await ReadAsync(await client.GetAsync("/v1/assistants", Ct));
        return (client, me["id"]!.GetValue<string>());
    }

    private static string Endpoint(string service = "https://fcm.googleapis.com/fcm/send/") => service + Guid.NewGuid().ToString("N");

    private static object Subscription(string endpoint, string? label = null) => new
    {
        endpoint,
        p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]),
        auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
        label,
    };

    private static async Task<JsonNode> SubscribeAsync(HttpClient client, string endpoint, string? label = null) =>
        await ReadAsync(await client.PostAsJsonAsync("/v1/push-devices", Subscription(endpoint, label), Ct));

    private static async Task<JsonArray> DevicesAsync(HttpClient client) =>
        (await ReadAsync(await client.GetAsync("/v1/push-devices", Ct)))["devices"]?.AsArray() ?? [];

    private static Task<HttpResponseMessage> PreferAsync(HttpClient client, object body) => client.PostAsJsonAsync("/v1/notification-preferences", body, Ct);

    private async Task<int> RunAsync(DateTimeOffset now, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? on = null)
    {
        await using var scope = (on ?? fixture.Factory).Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationScheduler>().RunOnceAsync(now, Ct);
    }

    private static async Task<string> RecipeAsync(HttpClient parent, string title, int simmerMinutes)
    {
        var created = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title,
            servings = 4,
            ingredients = new object[] { new { name = "beef chuck", quantity = 1.0, unit = "kg" } },
            method = new object[]
            {
                new { text = "Brown the beef." },
                new { text = "Simmer it.", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = simmerMinutes } },
            },
        }, Ct));
        return created["id"]!.GetValue<string>();
    }

    private IReadOnlyList<Notice> To(string endpoint) => fixture.Pushes.To(endpoint);

    [Fact]
    public async Task Without_a_token_nothing_is_reachable()
    {
        using var anonymous = await fixture.ApiClientAsync(null);
        foreach (var url in new[] { "/v1/push-config", "/v1/push-devices", "/v1/notification-preferences" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url, Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/v1/push-devices", Subscription(Endpoint()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/v1/push-devices:test", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_signing_key_is_made_once_and_the_same_every_time()
    {
        var (client, _) = await PersonAsync("child", "Kira");
        var first = (await ReadAsync(await client.GetAsync("/v1/push-config", Ct)))["publicKey"]!.GetValue<string>();
        var again = (await ReadAsync(await client.GetAsync("/v1/push-config", Ct)))["publicKey"]!.GetValue<string>();

        Assert.Equal(first, again);
        var point = Base64Url.DecodeFromChars(first);
        Assert.Equal(65, point.Length);
        Assert.Equal(0x04, point[0]);
        // Kept in the database, so another instance (or a restart) signs with the same key.
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Foyer.Host.Data.HomeDbContext>();
        Assert.Equal(first, db.VapidKeys.Single().PublicKey);
    }

    [Fact]
    public async Task A_child_signs_a_phone_up_turns_it_off_and_removes_it_and_another_person_cannot_touch_it()
    {
        var (child, _) = await PersonAsync("child", "Milo");
        var (parent, _) = await PersonAsync("parent", "Greta");
        var endpoint = Endpoint("https://web.push.apple.com/");

        var device = await SubscribeAsync(child, endpoint, "Milo's iPhone");
        var id = device["id"]!.GetValue<string>();
        Assert.Equal("Milo's iPhone", device["label"]!.GetValue<string>());
        Assert.True(device["enabled"]!.GetValue<bool>());
        Assert.Equal("web.push.apple.com", device["pushService"]!.GetValue<string>());
        // The keys are never handed back.
        Assert.Equal("", device["p256dh"]?.GetValue<string>() ?? "");
        Assert.Equal("", device["auth"]?.GetValue<string>() ?? "");

        // Subscribing again is the same device, not a second one.
        Assert.Equal(id, (await SubscribeAsync(child, endpoint))["id"]!.GetValue<string>());
        Assert.Single(await DevicesAsync(child), d => d!["endpoint"]!.GetValue<string>() == endpoint);

        // Another person: not theirs to see, change or remove.
        Assert.DoesNotContain(await DevicesAsync(parent), d => d!["id"]!.GetValue<string>() == id);
        Assert.Equal(HttpStatusCode.NotFound, (await parent.PatchAsJsonAsync($"/v1/push-devices/{id}", new { enabled = false }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await parent.DeleteAsync($"/v1/push-devices/{id}", Ct)).StatusCode);

        var off = await ReadAsync(await child.PatchAsJsonAsync($"/v1/push-devices/{id}", new { enabled = false }, Ct));
        Assert.False(off["enabled"]?.GetValue<bool>() ?? false);
        Assert.Equal("Milo's iPhone", off["label"]!.GetValue<string>());
        // Nothing on to send a test to.
        Assert.Equal(HttpStatusCode.BadRequest, (await child.PostAsJsonAsync("/v1/push-devices:test", new { }, Ct)).StatusCode);

        await ReadAsync(await child.DeleteAsync($"/v1/push-devices/{id}", Ct));
        Assert.DoesNotContain(await DevicesAsync(child), d => d!["id"]!.GetValue<string>() == id);
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://localhost/push")]
    [InlineData("https://127.0.0.1/push")]
    [InlineData("https://192.168.1.10/push")]
    [InlineData("https://nas.local/push")]
    [InlineData("https://postgres/push")]
    public async Task A_subscription_pointing_at_the_home_network_is_refused(string endpoint)
    {
        var (client, _) = await PersonAsync("parent", "Ivo");

        var response = await client.PostAsJsonAsync("/v1/push-devices", Subscription(endpoint), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("endpoint", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_test_reaches_each_device_that_is_on_and_a_gone_one_is_removed()
    {
        var (client, _) = await PersonAsync("parent", "Tess");
        var phone = Endpoint();
        var gone = Endpoint() + "/gone";
        await SubscribeAsync(client, phone);
        await SubscribeAsync(client, gone);

        var result = await ReadAsync(await client.PostAsJsonAsync("/v1/push-devices:test", new { }, Ct));

        Assert.Equal(1, result["delivered"]!.GetValue<int>());
        Assert.Equal(1, result["failed"]!.GetValue<int>());
        Assert.Equal("Foyer notifications are on", Assert.Single(To(phone)).Title);
        var left = await DevicesAsync(client);
        Assert.Contains(left, d => d!["endpoint"]!.GetValue<string>() == phone && d["lastSentTime"] is not null);
        Assert.DoesNotContain(left, d => d!["endpoint"]!.GetValue<string>() == gone);
    }

    [Fact]
    public async Task Preferences_start_at_each_kinds_default_and_only_what_is_given_changes()
    {
        var (child, _) = await PersonAsync("child", "Juno");

        static JsonNode Of(JsonNode preferences, string kind) => preferences["kinds"]!.AsArray().Single(k => k!["kind"]!.GetValue<string>() == "mise." + kind)!;
        static object Thaw(int daysBefore, string time) => new { kinds = new[] { new { kind = "mise.thaw", enabled = true, lead = new { daysBefore, time } } } };

        var start = await ReadAsync(await child.GetAsync("/v1/notification-preferences", Ct));
        Assert.Equal(NotificationKinds.All.Select(k => (true, "mise", "mise." + k.Id)),
            start["kinds"]!.AsArray().Where(k => k!["part"]!.GetValue<string>() == "mise").Select(k => (k!["enabled"]!.GetValue<bool>(), k["part"]!.GetValue<string>(), k["kind"]!.GetValue<string>())));
        Assert.Equal((1, "17:00"), (Of(start, "thaw")["lead"]!["daysBefore"]!.GetValue<int>(), Of(start, "thaw")["lead"]!["time"]!.GetValue<string>()));
        Assert.Null(Of(start, "start_by")["lead"]);

        var changed = await ReadAsync(await PreferAsync(child, new { kinds = new object[] { new { kind = "mise.plan_activity", enabled = false }, new { kind = "mise.thaw", enabled = true, lead = new { daysBefore = 3, time = "07:30" } } } }));
        Assert.False(Of(changed, "plan_activity")["enabled"]?.GetValue<bool>() ?? false);
        Assert.True(Of(changed, "start_by")["enabled"]!.GetValue<bool>());
        Assert.Equal("07:30", Of(changed, "thaw")["lead"]!["time"]!.GetValue<string>());

        // Turning thaw off keeps its lead.
        var thawOff = await ReadAsync(await PreferAsync(child, new { kinds = new[] { new { kind = "mise.thaw", enabled = false } } }));
        Assert.Equal(3, Of(thawOff, "thaw")["lead"]!["daysBefore"]!.GetValue<int>());

        Assert.Equal(HttpStatusCode.BadRequest, (await PreferAsync(child, new { kinds = new[] { new { kind = "mise.everything", enabled = true } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PreferAsync(child, new { kinds = new[] { new { kind = "mise.start_by", enabled = true, lead = new { daysBefore = 1, time = "07:30" } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PreferAsync(child, Thaw(8, "07:30"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PreferAsync(child, Thaw(1, "25:00"))).StatusCode);
    }

    [Fact]
    public async Task Anyone_names_a_meals_cooks_a_dish_names_its_meals_and_the_week_shows_them()
    {
        var (parent, mum) = await PersonAsync("parent", "Wren");
        var (child, kid) = await PersonAsync("child", "Ziggy");
        var date = FreshDay();
        var recipeId = await RecipeAsync(parent, Unique("Ragu "), 60);
        var meal = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId, servings = 4 }, Ct));
        var mealId = meal["id"]!.GetValue<string>();
        var side = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { withEntryId = mealId, recipeId, servings = 4 }, Ct));
        var sideId = side["id"]!.GetValue<string>();

        // A child offers to cook, on the side dish: it's the meal's.
        var set = await ReadAsync(await child.PostAsJsonAsync($"/mise/v1/meal-entries/{sideId}:cooks", new { personIds = new[] { kid, mum, kid } }, Ct));
        Assert.Equal(mealId, set["id"]!.GetValue<string>());
        Assert.Equal(new[] { kid, mum }.Order(), set["cookPersonIds"]!.AsArray().Select(p => p!.GetValue<string>()).Order());

        var week = await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{date:yyyy-MM-dd}", Ct));
        var entries = week["entries"]!.AsArray();
        foreach (var id in new[] { mealId, sideId })
        {
            var cooks = entries.Single(e => e!["id"]!.GetValue<string>() == id)!["cookPersonIds"]!.AsArray().Select(p => p!.GetValue<string>()).Order();
            Assert.Equal(new[] { kid, mum }.Order(), cooks);
        }

        var cleared = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{mealId}:cooks", new { personIds = Array.Empty<string>() }, Ct));
        Assert.Empty(cleared["cookPersonIds"]?.AsArray() ?? []);

        var stranger = await child.PostAsJsonAsync($"/mise/v1/meal-entries/{mealId}:cooks", new { personIds = new[] { Guid.NewGuid().ToString() } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, stranger.StatusCode);
        Assert.Contains("person_ids", await stranger.Content.ReadAsStringAsync(Ct));

        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{mealId}:cook", new { }, Ct));
        Assert.Equal(HttpStatusCode.BadRequest, (await child.PostAsJsonAsync($"/mise/v1/meal-entries/{mealId}:cooks", new { personIds = new[] { kid } }, Ct)).StatusCode);
    }

    /// <summary>How far ahead is the cook's own; how late is said in a server's files, so the household the other tests share isn't changed.</summary>
    [Fact]
    [Setting("mise.start_by_ahead")]
    [Setting("mise.start_by_worth")]
    public async Task Start_by_comes_as_far_ahead_and_as_late_as_was_chosen()
    {
        await using var home = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Mise:StartByWorth", "1200"));
        var (parent, cook) = await PersonAsync("parent", "Odile");
        var phone = Endpoint();
        await SubscribeAsync(parent, phone);
        await ReadAsync(await parent.PutAsJsonAsync("/v1/people/me/settings/mise.start_by_ahead", new { value = "40" }, Ct));
        async Task<(DateOnly, string)> MealAsync()
        {
            var (date, title) = (FreshDay(), Unique("Goulash "));
            var meal = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
                new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId = await RecipeAsync(parent, title, 120), servings = 4, serveTime = "18:30" }, Ct));
            await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}:cooks", new { personIds = new[] { cook } }, Ct));
            return (date, title);
        }

        // It starts at 16:30.
        var (date, title) = await MealAsync();
        await RunAsync(Local(date, 15, 49), home);
        Assert.Empty(To(phone));
        await RunAsync(Local(date, 15, 50), home);
        await RunAsync(Local(date, 16, 5), home);
        Assert.Equal($"Start {title} in 40 minutes", Assert.Single(To(phone)).Title);
        await RunAsync(Local(date, 16, 49), home);
        Assert.Equal([$"Start {title} in 40 minutes", $"Time to start {title}"], To(phone).Select(p => p.Title));

        // Nobody's told it's nearly time once it is, however long that would be worth sending.
        (date, title) = await MealAsync();
        await RunAsync(Local(date, 16, 31), home);
        Assert.Equal($"Time to start {title}", Assert.Single(To(phone), p => p.Title.Contains(title, StringComparison.Ordinal)).Title);

        // And 19 minutes late is no use to a home that hasn't said so.
        (date, title) = await MealAsync();
        await RunAsync(Local(date, 16, 49));
        Assert.DoesNotContain(To(phone), p => p.Title.Contains(title, StringComparison.Ordinal));
    }

    [Fact]
    [Setting("mise.thaw_worth")]
    [Setting("mise.timers_worth")]
    public async Task A_late_thaw_and_a_late_timer_are_sent_while_they_were_said_to_be_worth_it()
    {
        await using var home = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Mise:ThawWorth", "64800").UseSetting("Mise:TimersWorth", "600"));
        var (parent, _) = await PersonAsync("parent", "Thea");
        var phone = Endpoint();
        await SubscribeAsync(parent, phone);

        // Due at 5 the day before; this is 14 hours later.
        var (date, name) = (FreshDay(), Unique("Lasagne "));
        var batch = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions = 6 }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", freezerBatchId = batch["id"]!.GetValue<string>(), servings = 4 }, Ct));
        bool Thawed() => To(phone).Any(p => p.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
        await RunAsync(Local(date, 7, 0));
        Assert.False(Thawed());
        await RunAsync(Local(date, 7, 0), home);
        Assert.True(Thawed());

        var label = Unique("Beans");
        var timer = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/kitchen-timers", new { label, durationSeconds = 1200 }, Ct));
        var ends = DateTimeOffset.Parse(timer["endsAt"]?.GetValue<string>() ?? timer["endTime"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        await RunAsync(ends.AddMinutes(8));
        Assert.DoesNotContain(To(phone), p => p.Title == $"{label} is done");
        await RunAsync(ends.AddMinutes(8), home);
        Assert.Single(To(phone), p => p.Title == $"{label} is done");
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/kitchen-timers/{timer["id"]}:dismiss", new { }, Ct));
    }

    [Fact]
    public async Task Start_by_goes_to_the_meals_cook_15_minutes_ahead_and_at_the_time_once_each()
    {
        var (parent, cook) = await PersonAsync("parent", "Olive");
        var (other, _) = await PersonAsync("parent", "Pip");
        var (cookPhone, otherPhone) = (Endpoint(), Endpoint());
        await SubscribeAsync(parent, cookPhone);
        await SubscribeAsync(other, otherPhone);
        var date = FreshDay();
        var title = Unique("Beef ragu ");
        // Brown (no time), then 120 minutes: served at 18:30, it starts at 16:30.
        var recipeId = await RecipeAsync(parent, title, 120);
        var meal = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId, servings = 4, serveTime = "18:30" }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{meal["id"]}:cooks", new { personIds = new[] { cook } }, Ct));

        await RunAsync(Local(date, 16, 14));
        Assert.Empty(To(cookPhone));

        await RunAsync(Local(date, 16, 15));
        await RunAsync(Local(date, 16, 16)); // the next tick: already sent
        var headsUp = Assert.Single(To(cookPhone));
        Assert.Equal($"Start {title} in 15 minutes", headsUp.Title);
        Assert.Contains("4:30 pm", headsUp.Body);
        Assert.Contains("6:30 pm", headsUp.Body);
        Assert.Equal("/mise/cook", headsUp.Path);

        await RunAsync(Local(date, 16, 30));
        Assert.Equal($"Time to start {title}", To(cookPhone)[^1].Title);
        Assert.Equal(2, To(cookPhone).Count);
        // Not the cook: nothing.
        Assert.DoesNotContain(To(otherPhone), p => p.Title.Contains(title, StringComparison.Ordinal));

        // A roast (40 minutes a kilo) says when to start once its weight is kept on the meal: 1.5 kg served at 18:00 starts at 17:00.
        // The same people: every person added grows everyone-home servings for the whole suite's shared household.
        var roastDate = FreshDay();
        var roast = Unique("Roast pork ");
        var roastRecipe = (await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title = roast,
            servings = 4,
            ingredients = new object[] { new { name = "pork shoulder", quantity = 1.5, unit = "kg" } },
            method = new object[] { new { text = "Roast it.", timing = new { kind = "STEP_TIMING_KIND_PER_KG", minutesPerKg = 40 } } },
        }, Ct)))["id"]!.GetValue<string>();
        var roastMeal = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{roastDate:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId = roastRecipe, servings = 4, serveTime = "18:00" }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{roastMeal["id"]}:cooks", new { personIds = new[] { cook } }, Ct));

        await RunAsync(Local(roastDate, 17, 0)); // not weighed: it can't be worked back
        Assert.DoesNotContain(To(cookPhone), p => p.Title.Contains(roast, StringComparison.Ordinal));

        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{roastMeal["id"]}:roast", new { weightGrams = 1500 }, Ct));
        await RunAsync(Local(roastDate, 17, 1));
        var started = Assert.Single(To(cookPhone), p => p.Title == $"Time to start {roast}");
        Assert.Contains("6:00 pm", started.Body);

        // A freezer meal is worked back from the recipe that finishes it: 12 minutes of spaghetti for 18:00 starts at 17:48.
        // One with nothing to finish it has nothing to start.
        var spaghetti = await RecipeAsync(parent, Unique("Cook spaghetti "), 12);
        foreach (var (name, finishRecipeId, expected) in new[] { (Unique("Frozen ragu "), spaghetti, 1), (Unique("Frozen soup "), "", 0) })
        {
            var freezerDate = FreshDay();
            var batch = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions = 6, finishRecipeId }, Ct));
            var freezerMeal = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
                new { date = $"{freezerDate:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", freezerBatchId = batch["id"]!.GetValue<string>(), servings = 4, serveTime = "18:00" }, Ct));
            await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{freezerMeal["id"]}:cooks", new { personIds = new[] { cook } }, Ct));
            await RunAsync(Local(freezerDate, 17, 48));
            Assert.Equal(expected, To(cookPhone).Count(p => p.Title.StartsWith("Time to start", StringComparison.Ordinal) && p.Title.Contains(name, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task With_no_cook_named_start_by_goes_to_everyone_who_has_it_on()
    {
        var (parent, _) = await PersonAsync("parent", "Quinn");
        var (child, _) = await PersonAsync("child", "Rory");
        var (off, _) = await PersonAsync("parent", "Sage");
        var phones = (Parent: Endpoint(), Child: Endpoint(), Off: Endpoint());
        await SubscribeAsync(parent, phones.Parent);
        await SubscribeAsync(child, phones.Child);
        await SubscribeAsync(off, phones.Off);
        await ReadAsync(await PreferAsync(off, new { kinds = new[] { new { kind = "mise.start_by", enabled = false } } }));
        var date = FreshDay();
        var title = Unique("Stew ");
        var recipeId = await RecipeAsync(parent, title, 60);
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId, servings = 4, serveTime = "18:00" }, Ct));

        await RunAsync(Local(date, 17, 0));

        Assert.Contains(To(phones.Parent), p => p.Title == $"Time to start {title}");
        Assert.Contains(To(phones.Child), p => p.Title == $"Time to start {title}");
        Assert.DoesNotContain(To(phones.Off), p => p.Title.Contains(title, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Thawing_comes_by_each_persons_own_lead_even_days_ahead()
    {
        var (parent, me) = await PersonAsync("parent", "Tarn");
        var (early, _) = await PersonAsync("parent", "Uma");
        var (myPhone, earlyPhone) = (Endpoint(), Endpoint());
        await SubscribeAsync(parent, myPhone);
        await SubscribeAsync(early, earlyPhone);
        await ReadAsync(await PreferAsync(early, new { kinds = new[] { new { kind = "mise.thaw", enabled = true, lead = new { daysBefore = 2, time = "08:00" } } } }));
        var date = FreshDay();
        var name = Unique("Lasagne ");
        var batch = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions = 6 }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", freezerBatchId = batch["id"]!.GetValue<string>(), servings = 4 }, Ct));

        // Two days before at 8: the one who asked for it early.
        await RunAsync(Local(date.AddDays(-2), 8, 0));
        var thaw = Assert.Single(To(earlyPhone), p => p.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
        Assert.Equal($"Move the {NotificationRules.InSentence(name)} to the fridge", thaw.Title);
        Assert.Contains("dinner", thaw.Body);
        Assert.Equal($"/mise/plan/{date:yyyy-MM-dd}/day/{date:yyyy-MM-dd}", thaw.Path);
        Assert.DoesNotContain(To(myPhone), p => p.Title.Contains(name, StringComparison.OrdinalIgnoreCase));

        // The day before at 5 (the default): me, once.
        await RunAsync(Local(date.AddDays(-1), 17, 0));
        await RunAsync(Local(date.AddDays(-1), 17, 1));
        Assert.Single(To(myPhone), p => p.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
        Assert.Single(To(earlyPhone), p => p.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
        // The household moves to Perth, where it's 5 pm two hours later: that's the same reminder, not another.
        try
        {
            (await parent.PutAsJsonAsync("/v1/settings/home.time_zone", new { value = "Australia/Perth" }, Ct)).EnsureSuccessStatusCode();
            await RunAsync(Local(date.AddDays(-1), 19, 1));
            Assert.Single(To(myPhone), p => p.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            (await parent.PutAsJsonAsync("/v1/settings/home.time_zone", new { value = "Australia/Brisbane" }, Ct)).EnsureSuccessStatusCode();
        }

        _ = me;
    }

    [Fact]
    public async Task A_kitchen_timer_running_out_tells_whoever_set_it()
    {
        var (parent, _) = await PersonAsync("parent", "Vic");
        var (other, _) = await PersonAsync("parent", "Wes");
        var (phone, otherPhone) = (Endpoint(), Endpoint());
        await SubscribeAsync(parent, phone);
        await SubscribeAsync(other, otherPhone);
        var label = Unique("Pasta");
        var timer = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/kitchen-timers", new { label, durationSeconds = 600 }, Ct));
        var ends = DateTimeOffset.Parse(timer["endsAt"]?.GetValue<string>() ?? timer["endTime"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);

        await RunAsync(ends.AddSeconds(-5));
        Assert.DoesNotContain(To(phone), p => p.Title.Contains(label, StringComparison.Ordinal));
        await RunAsync(ends.AddSeconds(5));
        await RunAsync(ends.AddSeconds(35));

        Assert.Single(To(phone), p => p.Title == $"{label} is done");
        Assert.DoesNotContain(To(otherPhone), p => p.Title.Contains(label, StringComparison.Ordinal));
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/kitchen-timers/{timer["id"]}:dismiss", new { }, Ct));
    }

    /// <summary>Cleared on its own, a timer that's done is dismissed. Not with the whole list, nor once somebody has given it more time; and dismissed by hand, it's off everybody's list.</summary>
    [Fact]
    public async Task A_timer_cleared_from_the_list_is_dismissed_and_one_cleared_with_the_rest_rings_on()
    {
        // No phone at all.
        var (parent, _) = await PersonAsync("parent", "Noor");
        async Task<(string Id, string Key)> DoneAsync()
        {
            var label = Unique("Rice");
            var timer = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/kitchen-timers", new { label, durationSeconds = 1 }, Ct));
            await Task.Delay(1200, Ct);
            await RunAsync(DateTimeOffset.UtcNow);
            var told = Assert.Single(await ToldAsync(), i => i!["title"]!.GetValue<string>() == $"{label} is done");
            return (timer["id"]!.GetValue<string>(), told!["key"]!.GetValue<string>());
        }

        async Task<JsonArray> ToldAsync() => (await ReadAsync(await parent.GetAsync("/v1/attention", Ct)))["items"]?.AsArray() ?? [];
        async Task<bool> RingsAsync(string id) => ((await ReadAsync(await parent.GetAsync("/mise/v1/kitchen-timers", Ct)))["timers"]?.AsArray() ?? []).Any(t => t!["id"]!.GetValue<string>() == id);
        async Task ClearAsync(object body) => (await parent.PostAsJsonAsync("/v1/attention:clear", body, Ct)).EnsureSuccessStatusCode();

        var (id, key) = await DoneAsync();
        await ClearAsync(new { keys = new[] { key }, all = true });
        await Task.Delay(3000, Ct);
        Assert.True(await RingsAsync(id));
        await ClearAsync(new { keys = new[] { key } });
        for (var i = 0; i < 100 && await RingsAsync(id); i++) await Task.Delay(100, Ct);
        Assert.False(await RingsAsync(id));

        // A minute more, from another screen, after the page was drawn.
        (id, key) = await DoneAsync();
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/kitchen-timers/{id}:addTime", new { seconds = 60 }, Ct));
        Assert.DoesNotContain(await ToldAsync(), i => i!["key"]!.GetValue<string>() == key);
        await ClearAsync(new { keys = new[] { key } });
        await Task.Delay(3000, Ct);
        Assert.True(await RingsAsync(id));
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/kitchen-timers/{id}:dismiss", new { }, Ct));

        (id, key) = await DoneAsync();
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/kitchen-timers/{id}:dismiss", new { }, Ct));
        Assert.DoesNotContain(await ToldAsync(), i => i!["key"]!.GetValue<string>() == key);
    }

    /// <summary>"Time to start" and "move it to the fridge" go once the meal is off the plan, put off, or being cooked.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("skip")]
    [InlineData("move")]
    [InlineData("cook")]
    [InlineData("start")]
    public async Task A_meals_reminders_go_when_its_dealt_with(string how)
    {
        var (parent, _) = await PersonAsync("parent", "Remy");
        var date = FreshDay();
        var (name, finish) = (Unique("Ragu "), await RecipeAsync(parent, Unique("Cook penne "), 12));
        var batch = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions = 6, finishRecipeId = finish }, Ct));
        var meal = (await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", freezerBatchId = batch["id"]!.GetValue<string>(), servings = 4, serveTime = "18:00" }, Ct)))["id"]!.GetValue<string>();
        await RunAsync(Local(date.AddDays(-1), 17, 0));
        await RunAsync(Local(date, 17, 48));
        Assert.Contains($"Time to start {name}", await parent.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);

        var at = $"/mise/v1/meal-entries/{meal}";
        using var done = how switch
        {
            "delete" => await parent.DeleteAsync(at, Ct),
            "skip" => await parent.PostAsJsonAsync(at + ":skip", new { reason = "" }, Ct),
            "move" => await parent.PostAsJsonAsync(at + ":move", new { date = $"{date.AddDays(1):yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER" }, Ct),
            "cook" => await parent.PostAsJsonAsync(at + ":cook", new { }, Ct),
            _ => await parent.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = finish, mealEntryId = meal }, Ct),
        };
        Assert.True(done.IsSuccessStatusCode, await done.Content.ReadAsStringAsync(Ct));
        var list = await parent.GetStringAsync("/v1/attention", Ct);
        Assert.DoesNotContain(name.Trim(), list, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The first round after a long stop, or after this was put in: what's long past is neither sent nor listed.</summary>
    [Fact]
    public async Task What_was_due_long_ago_isnt_listed()
    {
        var (parent, _) = await PersonAsync("parent", "Oona");
        var date = FreshDay();
        var (name, stew) = (Unique("Old curry "), Unique("Old stew "));
        var batch = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions = 6 }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", freezerBatchId = batch["id"]!.GetValue<string>(), servings = 4 }, Ct));
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_LUNCH", recipeId = await RecipeAsync(parent, stew, 60), servings = 4, serveTime = "12:30" }, Ct));
        // 5 pm the day before was the time to thaw it, and 11:30 to start the stew.
        await RunAsync(Local(date, 11, 50));
        var list = await parent.GetStringAsync("/v1/attention", Ct);
        Assert.DoesNotContain(NotificationRules.InSentence(name), list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(stew, list, StringComparison.Ordinal);
        await RunAsync(Local(date, 11, 35));
        Assert.Contains(stew, await parent.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_suggestion_a_vote_and_a_choice_are_told_to_the_others_and_never_to_whoever_did_it()
    {
        var (parent, _) = await PersonAsync("parent", "Xan");
        var (child, _) = await PersonAsync("child", "Yara");
        var (parentPhone, childPhone) = (Endpoint(), Endpoint());
        await SubscribeAsync(parent, parentPhone);
        await SubscribeAsync(child, childPhone);
        var date = FreshDay();
        var title = Unique("Tacos ");
        var recipeId = await RecipeAsync(parent, title, 20);

        var option = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId, status = "MEAL_ENTRY_STATUS_CANDIDATE" }, Ct));
        var suggested = await EventuallyAsync(childPhone, $"suggested {title}");
        Assert.Contains("Vote on the plan", suggested.Body);

        await ReadAsync(await child.PostAsJsonAsync($"/mise/v1/meal-entries/{option["id"]}:vote", new { }, Ct));
        var voted = await EventuallyAsync(parentPhone, $"voted for {title}");
        Assert.Contains("1 vote", voted.Body);

        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{option["id"]}:choose", new { }, Ct));
        await EventuallyAsync(childPhone, $"picked {title}");

        // Whoever did it heard nothing of their own doing.
        Assert.DoesNotContain(To(parentPhone), p => p.Title.EndsWith($"suggested {title}", StringComparison.Ordinal) || p.Title.EndsWith($"picked {title}", StringComparison.Ordinal));
        Assert.DoesNotContain(To(childPhone), p => p.Title.EndsWith($"voted for {title}", StringComparison.Ordinal));
    }

    /// <summary>Foyer may stop between a change and the telling of it: what's left is told later, once, and for no longer than it's worth.</summary>
    [Fact]
    [Setting("mise.plan_news_worth")]
    public async Task Plan_news_left_by_a_stop_is_told_once_and_only_while_its_worth_it()
    {
        await using var sooner = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Mise:PlanNewsWorth", "600"));
        // It has begun by now, and looked.
        sooner.CreateClient().Dispose();
        var (parent, _) = await PersonAsync("parent", "Zia");
        var (child, _) = await PersonAsync("child", "Abe");
        var (parentPhone, childPhone) = (Endpoint(), Endpoint());
        await SubscribeAsync(parent, parentPhone);
        await SubscribeAsync(child, childPhone);
        var (date, title) = (FreshDay(), Unique("Ramen "));
        var option = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", recipeId = await RecipeAsync(parent, title, 20), status = "MEAL_ENTRY_STATUS_CANDIDATE" }, Ct));
        await EventuallyAsync(childPhone, $"suggested {title}");
        var entry = Guid.Parse(option["id"]!.GetValue<string>());
        var subject = await PlanNewsAsync(db => db.MealEntries.Where(m => m.Id == entry).Select(m => m.CreatedBy).SingleAsync(Ct));

        // As a stop leaves them: rows that nothing woke the work for.
        async Task LeftAsync(int minutesAgo)
        {
            await RestsAsync();
            await PlanNewsAsync(db =>
            {
                db.PlanNews.Add(new() { Id = Guid.CreateVersion7(), What = PlanActivityKind.Chosen, EntryId = entry, ActorSubject = subject, ActorName = "Zia", At = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo) });
                return db.SaveChangesAsync(Ct);
            });
        }

        int Picked() => To(childPhone).Count(p => p.Title.EndsWith($"picked {title}", StringComparison.Ordinal));
        async Task TellAsync(IServiceProvider services)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetServices<IDueWork>().Single(w => w.Name == "plan-news").RunAsync(new(DateTimeOffset.UtcNow), Ct);
            Assert.Equal(0, await PlanNewsAsync(db => db.PlanNews.CountAsync(n => n.EntryId == entry, Ct)));
        }

        await LeftAsync(minutesAgo: 61);
        await TellAsync(fixture.Factory.Services);
        Assert.Equal(0, Picked());
        await LeftAsync(minutesAgo: 30);
        await TellAsync(sooner.Services);
        Assert.Equal(0, Picked());
        await LeftAsync(minutesAgo: 30);
        await TellAsync(fixture.Factory.Services);
        await TellAsync(fixture.Factory.Services);
        Assert.Equal(1, Picked());
        Assert.DoesNotContain(To(parentPhone), p => p.Title.EndsWith($"picked {title}", StringComparison.Ordinal));
    }

    /// <summary>A change that isn't saved isn't news: the two are one.</summary>
    [Fact]
    public async Task A_choice_that_fails_is_told_to_nobody()
    {
        var (parent, _) = await PersonAsync("parent", "Bea");
        var (child, _) = await PersonAsync("child", "Cal");
        var phone = Endpoint();
        await SubscribeAsync(child, phone);
        var (date, name) = (FreshDay(), Unique("Dumplings "));
        var batch = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions = 2 }, Ct));
        var option = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries",
            new { date = $"{date:yyyy-MM-dd}", slot = "MEAL_SLOT_DINNER", freezerBatchId = batch["id"]!.GetValue<string>(), servings = 2, status = "MEAL_ENTRY_STATUS_CANDIDATE" }, Ct));
        await EventuallyAsync(phone, $"suggested {name}");
        // Somebody has eaten them meanwhile.
        await PlanNewsAsync(db => db.FreezerBatches.Where(b => b.Name == name).ExecuteUpdateAsync(b => b.SetProperty(x => x.Portions, 0), Ct));

        using var refused = await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{option["id"]}:choose", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        await RestsAsync();
        Assert.DoesNotContain(To(phone), p => p.Title.EndsWith($"picked {name}", StringComparison.Ordinal));
    }

    private async Task<T> PlanNewsAsync<T>(Func<Mise.Server.Data.MiseDbContext, Task<T>> ask)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<Mise.Server.Data.MiseDbContext>());
    }

    /// <summary>Until the loop has nothing of the plan's news to do, and won't look again by itself for a while.</summary>
    private async Task RestsAsync()
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        for (var i = 0; i < 200; i++)
        {
            await using var ask = data.CreateCommand("SELECT count(*) FROM home.due WHERE part = 'mise' AND job = 'plan-news' AND taken_until IS NULL AND at > now() + interval '2 minutes'");
            if ((long)(await ask.ExecuteScalarAsync(Ct))! == 1) return;
            await Task.Delay(50, Ct);
        }

        Assert.Fail("The plan's news was still being looked for.");
    }

    /// <summary>Plan activity is sent in the background after the change commits: waits for it to arrive.</summary>
    private async Task<Notice> EventuallyAsync(string endpoint, string ending)
    {
        for (var i = 0; i < 100; i++)
        {
            if (To(endpoint).FirstOrDefault(p => p.Title.EndsWith(ending, StringComparison.Ordinal)) is { } found) return found;
            await Task.Delay(100, Ct);
        }

        throw new Xunit.Sdk.XunitException($"No push ending \"{ending}\" to {endpoint}; got: {string.Join(" | ", To(endpoint).Select(p => p.Title))}");
    }
}
