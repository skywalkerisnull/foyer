using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;
using Mise.Server.Notifications;

namespace Mise.IntegrationTests;

/// <summary>Worked out only when they're due, Mise's reminders are the same as when they're looked for all the time (ADR-0030).</summary>
[Collection(MiseCollection.First)]
public class ReminderTrialTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    // The Sunday the clocks go forward.
    private static readonly DateOnly Day = new(2091, 10, 7);

    private static DateTimeOffset Local(DateOnly date, int hour, int minute) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(new TimeOnly(hour, minute)), Sydney));

    private static async Task<JsonNode> SayAsync(HttpClient who, string path, object body)
    {
        using var response = await who.PostAsJsonAsync("/mise/v1/" + path, body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text.Length == 0 ? "{}" : text)!;
    }

    private static string Id(JsonNode of) => of["id"]!.GetValue<string>();

    /// <summary>When each was first found due.</summary>
    private sealed class Found : ITells
    {
        public Dictionary<(string Subject, string Kind, string About, DateTimeOffset Due), DateTimeOffset> First { get; } = [];
        public DateTimeOffset Now { get; set; }

        public Task<bool> SendOnceAsync(Listener to, NotificationKind kind, string about, DateTimeOffset due, Notice notice, CancellationToken ct)
        {
            First.TryAdd((to.Subject, kind.Id, about, due), Now);
            return Task.FromResult(false);
        }

        public Task WithdrawAsync(string about, string? occasion = null) => Task.CompletedTask;
    }

    private static async Task<DateTimeOffset?> LookAsync(IServiceProvider services, Found found, DateTimeOffset now)
    {
        await using var scope = services.CreateAsyncScope();
        var moments = new Moments(now);
        found.Now = now;
        await scope.ServiceProvider.GetRequiredService<NotificationScheduler>().RunAsync(moments, found, Ct);
        return moments.Next;
    }

    [Fact]
    public async Task Looking_when_its_due_finds_what_looking_all_the_time_does_and_no_later()
    {
        Assert.NotEqual(Sydney.GetUtcOffset(Local(Day, 0, 30)), Sydney.GetUtcOffset(Local(Day, 12, 0)));
        await using var home = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Home:TimeZone", "Australia/Sydney"));
        using var parent = await fixture.ApiClientAsync("parent", "Wim" + Guid.NewGuid().ToString("N")[..6]);
        await SayAsync(parent, "people:claim", new { });
        (await parent.GetAsync("/v1/assistants", Ct)).EnsureSuccessStatusCode();

        object Takes(string text, int minutes) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes } };
        async Task<string> RecipeAsync(string title, params object[] method) =>
            Id(await SayAsync(parent, "recipes", new { title, servings = 4, ingredients = new object[] { new { name = "bakers flour", quantity = 1.0, unit = "kg" } }, method }));
        Task<JsonNode> PlanAsync(DateOnly on, string slot, string? recipeId, string? serveTime, string? freezerBatchId = null) =>
            SayAsync(parent, "meal-entries", new { date = $"{on:yyyy-MM-dd}", slot = "MEAL_SLOT_" + slot, recipeId, freezerBatchId, servings = 4, serveTime });

        var stew = await RecipeAsync("Stew", new { text = "Brown it." }, Takes("Simmer it.", 120));
        var dough = await RecipeAsync("Slow bread", Takes("Mix it.", 20), new { text = "Leave it in the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 2 * 1440, shortestMinutes = 1440, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } },
            Takes("Bake it.", 40));
        var moved = await PlanAsync(Day, "DINNER", stew, "18:30");
        await PlanAsync(Day.AddDays(-1), "LUNCH", stew, "12:15");
        var bread = await PlanAsync(Day, "LUNCH", dough, "12:00");
        var batch = await SayAsync(parent, "freezer-batches", new { name = "Frozen soup", portions = 8 });
        var soup = await PlanAsync(Day.AddDays(-1), "DINNER", null, null, Id(batch));
        var (kitchen, timed) = (Guid.CreateVersion7(), Local(Day.AddDays(-2), 15, 7));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>();
            // Changed now and not then: pages go by the latest change to any timer.
            db.Add(new KitchenTimerEntity { Id = kitchen, Label = "Eggs", DurationSeconds = 600, State = KitchenTimerEntity.Running, StartedAt = timed.AddMinutes(-10), EndsAt = timed, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        var (often, due, looks, changes) = (new Found(), new Found(), 0, 0);
        var (from, until) = (Local(Day.AddDays(-5), 0, 0), Local(Day, 23, 0));
        var random = new Random(7);
        DateTimeOffset? next = from;
        for (var now = from; now <= until; now = now.AddMinutes(10))
        {
            // At the very time it said, not when the other looks.
            while (next <= now)
            {
                var at = next.Value;
                next = await LookAsync(home.Services, due, at);
                Assert.True(next is null || next > at, $"Looked at {at:O}, it's to be looked at again at {next:O}");
                looks++;
            }

            // Every few hours dinner is moved, sooner or later: a change has it looked at, whenever that was to be.
            if (random.Next(60) == 0)
            {
                await SayAsync(parent, $"meal-entries/{Id(moved)}:serveTime", new { serveTime = $"{random.Next(16, 21)}:{random.Next(6)}0" });
                next = await LookAsync(home.Services, due, now);
                changes++;
            }

            await LookAsync(home.Services, often, now);
        }

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<MiseDbContext>().Set<KitchenTimerEntity>().Where(t => t.Id == kitchen).ExecuteDeleteAsync(Ct);
        }

        string[] kinds = ["start_by", "early_steps", "thaw", "cook_timers"];
        Assert.Equal(kinds.Order(StringComparer.Ordinal), often.First.Keys.Select(k => k.Kind).Distinct().Order(StringComparer.Ordinal));
        foreach (var about in new[] { Id(moved), Id(bread), Id(soup), kitchen.ToString() }) Assert.Contains(often.First.Keys, k => k.About.Contains(about, StringComparison.Ordinal));
        Assert.Empty(often.First.Keys.Except(due.First.Keys));
        Assert.Empty(due.First.Keys.Except(often.First.Keys));
        Assert.All(often.First, f => Assert.InRange(f.Value - due.First[f.Key], TimeSpan.Zero, TimeSpan.FromMinutes(10)));
        Assert.InRange(changes, 5, 40);
        // Some 850 looks the other way.
        Assert.InRange(looks, 5, 60);
    }

    [Fact]
    public async Task A_timer_in_a_cook_and_the_next_turn_of_the_oven_are_known_before_theyre_due()
    {
        using var parent = await fixture.ApiClientAsync("parent", "Wim" + Guid.NewGuid().ToString("N")[..6]);
        await SayAsync(parent, "people:claim", new { });
        (await parent.GetAsync("/v1/assistants", Ct)).EnsureSuccessStatusCode();
        object Takes(string text, int minutes, int celsius) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes }, appliance = celsius > 0 ? "APPLIANCE_OVEN" : "APPLIANCE_UNSPECIFIED", celsius };
        var recipe = Id(await SayAsync(parent, "recipes", new { title = "Tray bake", servings = 4, ingredients = new object[] { new { name = "potatoes", quantity = 1.0, unit = "kg" } }, method = new[] { Takes("Chop it.", 50, 0), Takes("Bake it.", 30, 200) } }));
        var session = Id(await SayAsync(parent, "cook-sessions", new { recipeId = recipe }));
        await SayAsync(parent, $"cook-sessions/{session}/timers:start", new { stepNumber = 1 });
        try
        {
            var services = fixture.Factory.Services;
            var (found, now) = (new Found(), DateTimeOffset.UtcNow);
            // Each look is at the very time the one before said.
            for (var (at, n) = ((DateTimeOffset?)now, 0); n < 60 && at is { } time && time < now.AddHours(2); n++) at = await LookAsync(services, found, time);
            var ours = found.First.Where(f => f.Key.About.Contains(session, StringComparison.Ordinal) || f.Key.About.StartsWith("timer:", StringComparison.Ordinal)).ToList();
            Assert.Contains(ours, f => f.Key.About.StartsWith("timer:", StringComparison.Ordinal) && f.Key.Due > now.AddMinutes(49));
            Assert.Contains(ours, f => f.Key.About.StartsWith(session, StringComparison.Ordinal) && f.Key.Due > now);
            Assert.All(ours.Where(f => f.Key.Due > now), f => Assert.InRange(f.Value - f.Key.Due, TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        }
        finally
        {
            await SayAsync(parent, $"cook-sessions/{session}:finish", new { });
        }
    }

    /// <summary>While it's tried, the new way tells nobody, and what only one of the two finds is said.</summary>
    [Fact]
    public async Task The_new_way_only_notes_and_what_differs_is_known()
    {
        var subject = "trial-" + Guid.NewGuid().ToString("N")[..8];
        var (to, due) = (new Listener(subject, null, Guid.CreateVersion7()), DateTimeOffset.UtcNow);
        var notice = new Notice("Time to start", "", "/mise/cook", "start");
        var trial = new ReminderTrial(fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<ReminderTrial>.Instance);
        Assert.False(await new OnlyNotes(trial).SendOnceAsync(to, NotificationKinds.StartBy, "both", due, notice, Ct));
        await trial.FoundAsync(byNew: false, subject, "start_by", "both", due, Ct);
        await trial.FoundAsync(byNew: false, subject, "start_by", "old", due, Ct);
        await trial.FoundAsync(byNew: true, subject, "start_by", "new", due, Ct);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>();
        async Task<string> SaysAsync() => string.Join(' ', (await db.ReminderTrials.AsNoTracking().Where(r => r.Subject == subject).OrderBy(r => r.About).ToListAsync(Ct)).Select(r => $"{r.About}:{r.Outcome}"));
        // Not before both have had time to look.
        await trial.CompareAsync(Ct);
        Assert.Equal("both: new: old:", await SaysAsync());
        await db.ReminderTrials.Where(r => r.Subject == subject).ExecuteUpdateAsync(r => r.SetProperty(x => x.SeenAt, x => x.SeenAt.AddMinutes(-6)).SetProperty(x => x.OldAt, x => x.OldAt == null ? null : x.OldAt.Value.AddMinutes(-6)), Ct);
        await trial.CompareAsync(Ct);
        // Found six minutes after the old way did, it's late.
        Assert.Equal("both:2 new:4 old:3", await SaysAsync());
        // Found after all, it's compared again.
        await trial.FoundAsync(byNew: true, subject, "start_by", "old", due, Ct);
        await trial.CompareAsync(Ct);
        Assert.Equal("both:2 new:4 old:2", await SaysAsync());
        Assert.False(await scope.ServiceProvider.GetRequiredService<Foyer.Host.Data.HomeDbContext>().NotificationsSent.AnyAsync(n => n.PersonId == to.PersonId, Ct));
    }
}
