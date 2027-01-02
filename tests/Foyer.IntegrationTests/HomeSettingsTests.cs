using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Lumen;
using Foyer.Host.Notifications;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>What the home's own settings do on the pages and in the tables (ADR-0019).</summary>
public sealed class HomeSettingsTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task SetAsync(HttpClient api, string id, string value) => (await api.PutAsJsonAsync("/v1/settings/" + id, new { value }, Ct)).EnsureSuccessStatusCode();
    private static async Task MineAsync(HttpClient api, string id, string value) => (await api.PutAsJsonAsync("/v1/people/me/settings/" + id, new { value }, Ct)).EnsureSuccessStatusCode();

    private static async Task<object?> SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    [Setting("home.theme")]
    public async Task A_phone_keeps_its_own_theme_and_otherwise_has_its_persons()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var other = await foyer.SignInAsync("alex");
        async Task<string> OnAsync(HttpClient who) => (await who.GetStringAsync("/", Ct)) is var page && page.Contains("data-theme=\"dark\"", StringComparison.Ordinal) ? "dark" : page.Contains("data-theme=\"light\"", StringComparison.Ordinal) ? "light" : "auto";
        Assert.Equal("auto", await OnAsync(alex));
        await ConnectionTests.PostAsync(alex, "/settings/yours", ("id", "home.theme"), ("value", "dark"));
        Assert.Equal(("dark", "dark"), (await OnAsync(alex), await OnAsync(other)));

        // From its menu: this one's alone, as the phone is among them.
        await ConnectionTests.PostAsync(alex, "/theme", ("theme", "light"));
        Assert.Equal(("light", "dark"), (await OnAsync(alex), await OnAsync(other)));
        await ConnectionTests.PostAsync(alex, "/theme", ("theme", "auto"));
        Assert.Equal(("auto", "dark"), (await OnAsync(alex), await OnAsync(other)));
        // The same as everywhere is no choice of its own.
        await ConnectionTests.PostAsync(alex, "/theme", ("theme", "dark"));
        await ConnectionTests.PostAsync(other, "/settings/yours", ("id", "home.theme"), ("value", "light"));
        Assert.Equal(("light", "light"), (await OnAsync(alex), await OnAsync(other)));
    }

    [Theory, InlineData(false), InlineData(true)]
    [Setting("home.clock")]
    [Setting("home.parts_order")]
    public async Task The_clock_and_the_order_of_parts_are_each_persons(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        await SetAsync(parent, "home.clock", "24");
        await SetAsync(parent, "home.parts_order", "beta,alpha");
        await Arrangement.SettleAsync();
        // In the switcher of a page drawn where the part runs, too.
        foreach (var path in new[] { "/", "/alpha/plan" })
        {
            // The part's own container asks what's new every two seconds.
            var page = await alex.GetStringAsync(path, Ct);
            for (var i = 0; i < 40 && !(page.Contains("data-clock=\"24\"", StringComparison.Ordinal) && IsBetaFirst(page)); i++)
            {
                await Task.Delay(150, Ct);
                page = await alex.GetStringAsync(path, Ct);
            }

            Assert.Contains("data-clock=\"24\"", page, StringComparison.Ordinal);
            Assert.True(IsBetaFirst(page), $"The order chosen isn't that of {path}.");
        }

        await ConnectionTests.PostAsync(alex, "/settings/yours", ("id", "home.clock"), ("value", "12"));
        Assert.DoesNotContain("data-clock", await alex.GetStringAsync("/", Ct), StringComparison.Ordinal);
        // A child isn't asked for an order: it would name what's closed to them.
        using var child = await foyer.ApiAsync("child");
        Assert.DoesNotContain("home.parts_order", await child.GetStringAsync("/v1/people/me/settings", Ct), StringComparison.Ordinal);

        // The two were saved one after the other, so the container may have asked in between.
        static bool IsBetaFirst(string page) => page.IndexOf("data-to=\"beta\"", StringComparison.Ordinal) is > 0 and var beta && beta < page.IndexOf("data-to=\"alpha\"", StringComparison.Ordinal);
    }

    [Fact]
    [Setting("home.lumen_talks_kept")]
    public async Task Keeping_conversations_for_less_says_how_many_go_and_asks()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Arrangement.WithLumen);
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        await alex.GetStringAsync("/", Ct);
        foreach (var days in new[] { 1, 100, 200 })
        {
            await SqlAsync(foyer, $"INSERT INTO home.lumen_conversations (id, person_id, title, asked_at) SELECT gen_random_uuid(), id, 'Dinner', now() - interval '{days} days' FROM home.people WHERE subject = 'alex'");
        }

        async Task TidyAsync()
        {
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            await LumenKeeping.TidyAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), scope.ServiceProvider.GetRequiredService<SettingsReader>(), DateTimeOffset.UtcNow, Ct);
        }

        async Task<long> LeftAsync() => (long)(await SqlAsync(foyer, "SELECT count(*) FROM home.lumen_conversations"))!;
        await TidyAsync();
        Assert.Equal(3, await LeftAsync());

        // Not told, or told of fewer, it isn't changed.
        const string kept = "/v1/settings/home.lumen_talks_kept";
        Assert.Equal(2, (await parent.GetFromJsonAsync<JsonElement>(kept + "/effect?value=90", Ct)).GetProperty("deletes").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PutAsJsonAsync(kept, new { value = "90" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PutAsJsonAsync(kept, new { value = "90", deletes = 1 }, Ct)).StatusCode);

        // The page asks, with how many, and nothing is changed until it's pressed.
        var asks = await ConnectionTests.PostAsync(alex, "/settings/value", ("id", "home.lumen_talks_kept"), ("value", "90"));
        Assert.Equal("/settings/deletes?id=home.lumen_talks_kept&value=90", asks.Headers.Location?.ToString());
        var page = await alex.GetStringAsync(asks.Headers.Location, Ct);
        Assert.Contains("Delete 2 conversations with Lumen?", page, StringComparison.Ordinal);
        Assert.Contains("You can put it back until then", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Dinner", page, StringComparison.Ordinal);
        await TidyAsync();
        Assert.Equal(3, await LeftAsync());

        var saved = await ConnectionTests.PostAsync(alex, "/settings/value", ("id", "home.lumen_talks_kept"), ("value", "90"), ("deletes", "2"));
        Assert.Contains("saved=home.lumen_talks_kept", saved.Headers.Location!.ToString(), StringComparison.Ordinal);
        await TidyAsync();
        Assert.Equal(3, await LeftAsync());

        // Not for a week. Whoever's they are is told, and an assistant isn't.
        async Task<string> BellAsync() => await alex.GetStringAsync("/attention", Ct);
        Assert.Contains("2 old conversations with Lumen will be deleted", await BellAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("conversations with Lumen", await parent.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);
        // Put back, and there's nothing to tell.
        await SetAsync(parent, "home.lumen_talks_kept", "forever");
        Assert.DoesNotContain("conversations with Lumen", await BellAsync(), StringComparison.Ordinal);

        (await parent.PutAsJsonAsync(kept, new { value = "90", deletes = 2 }, Ct)).EnsureSuccessStatusCode();
        await SqlAsync(foyer, "UPDATE home.setting_values SET changed_at = now() - interval '6 days 23 hours' WHERE setting = 'home.lumen_talks_kept'");
        await TidyAsync();
        Assert.Equal(3, await LeftAsync());
        await SqlAsync(foyer, "UPDATE home.setting_values SET changed_at = now() - interval '7 days 1 minute' WHERE setting = 'home.lumen_talks_kept'");
        await TidyAsync();
        Assert.Equal(1, await LeftAsync());
        // Longer deletes nothing, so it isn't asked.
        await SetAsync(parent, "home.lumen_talks_kept", "365");
    }

    [Fact]
    [Setting("home.quiet")]
    [Setting("home.quiet_from")]
    [Setting("home.quiet_until")]
    public async Task In_quiet_hours_only_what_cant_wait_is_sent_and_the_rest_is_said_once_after()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, s =>
        {
            // Only what's asked for here says it: the loop would as soon as quiet hours are turned off.
            foreach (var own in s.Where(d => d.ImplementationType == typeof(Foyer.Host.Due.DueLoop)).ToList()) s.Remove(own);
        });
        using var parent = await foyer.ApiAsync("parent");
        (await parent.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://web.push.apple.com/quiet", p256dh = System.Buffers.Text.Base64Url.EncodeToString([0x04, .. new byte[64]]), auth = System.Buffers.Text.Base64Url.EncodeToString(new byte[16]) }, Ct)).EnsureSuccessStatusCode();
        // From an hour ago to an hour on, by the home's clock.
        var home = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        await MineAsync(parent, "home.quiet_from", home.AddHours(-1).ToString("HH:mm"));
        await MineAsync(parent, "home.quiet_until", home.AddHours(1).ToString("HH:mm"));
        await MineAsync(parent, "home.quiet", "true");

        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
        var waits = Alpha.Dinner with { ListedFor = TimeSpan.FromHours(6) };
        async Task TellAsync(NotificationKind kind, string about)
        {
            foreach (var to in await notifier.ListenersAsync("alpha", kind, Ct)) await notifier.SendOnceAsync("alpha", kind, to.Subject, about, DateTimeOffset.UtcNow, new(about, "", "/alpha/plan", about), Ct);
        }

        async Task OverAsync(double minutes) => await AfterQuiet.RunAsync(scope.ServiceProvider, DateTimeOffset.UtcNow.AddMinutes(minutes), Ct);
        async Task<string> KeyOfAsync(string title) => (await parent.GetFromJsonAsync<JsonElement>("/v1/attention", Ct)).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == title).GetProperty("key").GetString()!;
        // Worked out twice, as when two containers run, it's one thing and still to be told.
        var due = DateTimeOffset.UtcNow;
        for (var i = 0; i < 2; i++)
            foreach (var to in await notifier.ListenersAsync("alpha", waits, Ct)) Assert.Equal(i == 0, await notifier.SendOnceAsync("alpha", waits, to.Subject, "soup", due, new("soup", "", "/alpha/plan", "soup"), Ct));
        await TellAsync(waits, "pie");
        await TellAsync(waits, "stew");
        // Never on the list, and not lost for that.
        await TellAsync(waits with { ListedFor = TimeSpan.Zero }, "vote");
        Assert.Empty(foyer.Pushes.Sent);
        Assert.Contains("soup", await parent.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);
        await TellAsync(waits with { AnyHour = true }, "timer");
        Assert.Equal(["timer"], foyer.Pushes.Sent.Select(s => s.Notice.Title));
        // Said again under the same tag, it's one thing.
        foreach (var to in await notifier.ListenersAsync("alpha", waits, Ct)) await notifier.SendOnceAsync("alpha", waits, to.Subject, "pie again", DateTimeOffset.UtcNow, new("pie again", "", "/alpha/plan", "pie"), Ct);
        // Withdrawn, opened or cleared while it was quiet, there's nothing left to see of it.
        (await parent.PostAsJsonAsync("/v1/attention:clear", new { keys = new[] { await KeyOfAsync("stew") } }, Ct)).EnsureSuccessStatusCode();

        foreach (var to in await notifier.ListenersAsync("alpha", waits, Ct)) await notifier.SendOnceAsync("alpha", waits, to.Subject, "roast", DateTimeOffset.UtcNow, new("roast", "", "/alpha/plan", "roast", "meal:roast"), Ct);
        await notifier.WithdrawAsync("alpha", "meal:roast", ct: Ct);
        await TellAsync(waits, "salad");
        (await parent.PostAsJsonAsync("/v1/attention:open", new { key = await KeyOfAsync("salad") }, Ct)).EnsureSuccessStatusCode();

        // Not before they're over, and then once.
        await OverAsync(0);
        Assert.Single(foyer.Pushes.Sent);
        for (var i = 0; i < 2; i++) await OverAsync(61 + i);
        Assert.Equal($"There are 2 things to see. Also: {Alpha.Dinner.Title}.", Assert.Single(foyer.Pushes.Sent.Skip(1)).Notice.Body);

        // Moved later: what was told isn't told again.
        await MineAsync(parent, "home.quiet_until", home.AddHours(2).ToString("HH:mm"));
        await OverAsync(121);
        Assert.Equal(2, foyer.Pushes.Sent.Count);
        // Turned off part-way: what was held is told at once.
        await TellAsync(waits, "curry");
        await OverAsync(0);
        Assert.Equal(2, foyer.Pushes.Sent.Count);
        await MineAsync(parent, "home.quiet", "false");
        await OverAsync(0);
        Assert.Equal("There's 1 thing to see.", foyer.Pushes.Sent.Last().Notice.Body);
        Assert.Equal(3, foyer.Pushes.Sent.Count);

        // Its time ran out before anybody saw it: named, as it's nowhere to be seen.
        await MineAsync(parent, "home.quiet", "true");
        await TellAsync(Alpha.Dinner, "late");
        await SqlAsync(foyer, "DELETE FROM home.notices");
        await MineAsync(parent, "home.quiet", "false");
        await OverAsync(0);
        Assert.Equal($"{Alpha.Dinner.Title}.", foyer.Pushes.Sent.Last().Notice.Body);
        Assert.Equal(4, foyer.Pushes.Sent.Count);

        // Every container looks at the same moment, and one of them says it.
        await MineAsync(parent, "home.quiet", "true");
        await TellAsync(waits, "bread");
        await TellAsync(waits, "cake");
        await MineAsync(parent, "home.quiet", "false");
        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var each = foyer.Front.Services.CreateAsyncScope();
            await AfterQuiet.RunAsync(each.ServiceProvider, DateTimeOffset.UtcNow, Ct);
        }));
        Assert.Equal("There are 2 things to see.", foyer.Pushes.Sent.Last().Notice.Body);
        Assert.Equal(5, foyer.Pushes.Sent.Count);
    }

    /// <summary>A container that stops as it says what there was: it isn't lost, and the next says it.</summary>
    [Fact]
    public async Task Stopped_as_it_said_what_there_was_the_next_says_it()
    {
        var pushes = new NotificationTests.CutOff();
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, s =>
        {
            s.AddSingleton<IPushTransport>(pushes);
            // Only what's asked for here says it.
            foreach (var own in s.Where(d => d.ImplementationType == typeof(Foyer.Host.Due.DueLoop)).ToList()) s.Remove(own);
        });
        using var parent = await foyer.ApiAsync("parent");
        (await parent.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://web.push.apple.com/quiet", p256dh = System.Buffers.Text.Base64Url.EncodeToString([0x04, .. new byte[64]]), auth = System.Buffers.Text.Base64Url.EncodeToString(new byte[16]) }, Ct)).EnsureSuccessStatusCode();
        var home = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        await MineAsync(parent, "home.quiet_from", home.AddHours(-1).ToString("HH:mm"));
        await MineAsync(parent, "home.quiet_until", home.AddHours(1).ToString("HH:mm"));
        await MineAsync(parent, "home.quiet", "true");
        async Task<Moments> OverAsync(double minutes, CancellationToken ct)
        {
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            var moments = new Moments(DateTimeOffset.UtcNow.AddMinutes(minutes));
            await AfterQuiet.RunAsync(scope.ServiceProvider, moments, ct);
            return moments;
        }

        await using (var scope = foyer.Front.Services.CreateAsyncScope())
        {
            var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
            foreach (var to in await notifier.ListenersAsync("alpha", Alpha.Dinner, Ct)) await notifier.SendOnceAsync("alpha", Alpha.Dinner, to.Subject, "tart", DateTimeOffset.UtcNow, new("tart", "", "/alpha/plan", "tart"), Ct);
        }

        await MineAsync(parent, "home.quiet", "false");
        using var stopping = new CancellationTokenSource();
        pushes.Hang = true;
        var saying = OverAsync(0, stopping.Token);
        await pushes.Asked.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        // Another that looks meanwhile leaves it to this one.
        pushes.Hang = false;
        var left = await OverAsync(0, Ct);
        Assert.Empty(pushes.Sent);
        // And looks again once that one has had its time, as it may have stopped.
        Assert.InRange((left.Next!.Value - left.Now).TotalSeconds, 5, 20);
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saying);
        for (var i = 1; i < 3; i++) await OverAsync(i, Ct);
        Assert.Equal("There's 1 thing to see.", Assert.Single(pushes.Sent).Body);
    }

    [Fact]
    [Setting("home.cleared_for")]
    [Setting("home.assistant_grant")]
    [Setting("home.lumen_draft_life")]
    [Setting("home.weather_hours_shown")]
    [Setting("home.weather_days_shown")]
    [Setting("home.calendar_days")]
    public async Task What_the_pages_ask_for_is_what_was_chosen()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        await SetAsync(parent, "home.calendar_days", "3");
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(await alex.GetStringAsync("/calendar?view=list", Ct), "<section aria-labelledby=\"d-"));

        await using var scope = foyer.Front.Services.CreateAsyncScope();
        await SetAsync(parent, "home.cleared_for", "7");
        Assert.Equal(7, (DateTimeOffset.UtcNow - scope.ServiceProvider.GetRequiredService<ClearedAttention>().Oldest).TotalDays, 0.01);

        // A web calendar is only ever offered as "busy" to begin with: whoever wants more says so.
        Assert.Matches("<option value=\"2\" selected[^>]*>Only when I", await alex.GetStringAsync("/calendar/calendars", Ct));
    }
}
