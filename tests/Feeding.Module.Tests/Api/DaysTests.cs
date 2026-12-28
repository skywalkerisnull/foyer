using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

/// <summary>Which day something falls on is decided where the family is, daylight saving included.</summary>
public class DaysTests(Containers containers)
{
    private const string Sydney = "Australia%2FSydney";

    [Fact]
    public async Task Either_side_of_midnight_is_a_different_day()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // Summer time began at 02:00 on 4 October 2026, so that day began at +10 and ended at +11.
        foreach (var at in (string[])["2026-10-03T13:59Z", "2026-10-03T14:01Z", "2026-10-04T12:59Z", "2026-10-04T13:01Z"]) await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At(at) });
        var all = await api.GetAsync<ListTimelineResponse>($"timeline?from=2026-10-03&to=2026-10-05&time_zone={Sydney}");
        Assert.Equal(["2026-10-05", "2026-10-04", "2026-10-04", "2026-10-03"], all.Entries.Select(e => e.Date));
        var day = await api.GetAsync<ListTimelineResponse>($"timeline?from=2026-10-04&to=2026-10-04&time_zone={Sydney}");
        Assert.Equal([Rest.At("2026-10-04T12:59Z"), Rest.At("2026-10-03T14:01Z")], day.Entries.Select(e => e.Time));
    }

    [Fact]
    public async Task The_repeated_hour_keeps_the_instant_it_was_sent()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // 02:30 came twice on 5 April 2026.
        foreach (var at in (string[])["2026-04-04T15:30Z", "2026-04-04T16:30Z"])
        {
            var made = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At(at) });
            Assert.Equal(Rest.At(at), (await api.GetAsync<Feed>($"feeds/{made.Id}")).Time);
        }
    }

    [Fact]
    public async Task The_timeline_has_every_kind_and_a_sleep_on_the_day_it_ended()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-07-01T09:00Z"), EndTime = Rest.At("2026-07-01T20:00Z") });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-07-01T21:00Z"), Wet = NappySize.Small });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.At("2026-07-01T22:00Z") });
        var gone = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Time = Rest.At("2026-07-01T23:00Z") });
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{gone.Id}");
        var path = $"timeline?from=2026-07-02&to=2026-07-02&time_zone={Sydney}";
        var day = (await api.GetAsync<ListTimelineResponse>(path)).Entries;
        Assert.Equal([EntryKind.Dose, EntryKind.Nappy, EntryKind.Sleep], day.Select(e => e.Kind));
        Assert.Equal(("Sleep · 11h", "19:00 – 06:00"), (day[2].Title, day[2].Detail));
        Assert.Equal((Rest.At("2026-07-01T09:00Z"), false, null), (day[2].StartTime, day[2].UnderWay, day[1].StartTime));
        var deleted = (await api.GetAsync<ListTimelineResponse>(path + "&show_deleted=true")).Entries[0];
        Assert.Equal((EntryKind.Feed, gone.Id, true), (deleted.Kind, deleted.Id, deleted.Deleted));
    }

    /// <summary>As on the Sleep page and the charts: a night is the morning's.</summary>
    [Fact]
    public async Task A_nights_sleep_is_the_day_its_over()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // Where it's about six in the morning.
        var zone = TimeZoneInfo.GetSystemTimeZones().First(z => z.HasIanaId && z.Id.Contains('/') && TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, z).Hour is 5 or 6);
        var path = "today?time_zone=" + Uri.EscapeDataString(zone.Id);
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(34), EndTime = Rest.Ago(25) }); // Yesterday's.
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(11), EndTime = Rest.Ago(2) });
        Assert.Equal((1, 540), await api.GetAsync<GetTodayResponse>(path) is var night ? (night.Sleeps, night.SleepMinutes) : default);
        // One under way is today's, whenever it began.
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        Assert.Equal((2, 600), await api.GetAsync<GetTodayResponse>(path) is var now ? (now.Sleeps, now.SleepMinutes) : default);
    }

    [Fact]
    public async Task Today_adds_up_the_day()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // Somewhere it's about midday now, so that hours either way are the same day.
        var zone = TimeZoneInfo.GetSystemTimeZones().First(z => z.HasIanaId && z.Id.Contains('/') && TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, z).Hour is 11 or 12);
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Old", IntervalHours = 4 });
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 500, Time = Rest.Ago(30) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, BreastMinutes = 12, Ebm = true, EbmMl = 60, VitaminD = true, Time = Rest.Ago(4) });
        var last = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 110, Time = Rest.Ago(2) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Time = Rest.Ago(3) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Dirty = NappySize.Small, Time = Rest.Ago(2) });
        var slept = await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(5), EndTime = Rest.Ago(4) });
        var path = "today?time_zone=" + Uri.EscapeDataString(zone.Id);
        var today = await api.GetAsync<GetTodayResponse>(path);
        Assert.Equal(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("yyyy-MM-dd"), today.Date);
        Assert.Equal((2, 12, 60, 110, true), (today.Feeds, today.BreastMinutes, today.EbmMl, today.FormulaMl, today.VitaminD));
        Assert.Equal((2, 2, 1), (today.Nappies, today.Wet, today.Dirty));
        Assert.Equal((1, 60, null, slept.EndTime), (today.Sleeps, today.SleepMinutes, today.CurrentSleep, today.AwakeSince));
        // By its times, as on the Sleep page: the length kept beside them has been wrong. Over a day long, one of its times is.
        await using (var db = new Npgsql.NpgsqlConnection(app.Tables))
        {
            await db.OpenAsync(TestContext.Current.CancellationToken);
            await using var odd = new Npgsql.NpgsqlCommand("""UPDATE "SleepSessions" SET "DurationMinutes" = 5""", db);
            await odd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            Assert.Equal((1, 60), await api.GetAsync<GetTodayResponse>(path) is var right ? (right.Sleeps, right.SleepMinutes) : default);
            await using var over = new Npgsql.NpgsqlCommand("""UPDATE "SleepSessions" SET "EndTime" = "StartTime" + interval '25 hours'""", db);
            await over.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            Assert.Equal((0, 0), await api.GetAsync<GetTodayResponse>(path) is var without ? (without.Sleeps, without.SleepMinutes) : default);
            await using var back = new Npgsql.NpgsqlCommand("""UPDATE "SleepSessions" SET "EndTime" = "StartTime" + interval '1 hour', "DurationMinutes" = 60""", db);
            await back.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(last, today.LastFeed);
        Assert.Equal("Panadol", Assert.Single(today.Medicines).Name);

        var asleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest());
        today = await api.GetAsync<GetTodayResponse>(path);
        Assert.Equal((asleep, null), (today.CurrentSleep, today.AwakeSince));
    }

    [Fact]
    public async Task Without_a_real_zone_or_date_its_refused()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["time_zone"], (await api.RefusedAsync(HttpMethod.Get, "today")).Keys);
        Assert.Equal(["time_zone"], (await api.RefusedAsync(HttpMethod.Get, "today?time_zone=Mars%2FBase")).Keys);
        Assert.Equal(["from", "to"], (await api.RefusedAsync(HttpMethod.Get, $"timeline?from=4%2F10%2F2026&time_zone={Sydney}")).Keys.Order());
        Assert.Equal(["to"], (await api.RefusedAsync(HttpMethod.Get, $"timeline?from=2026-01-01&to=2026-04-04&time_zone={Sydney}")).Keys);
    }
}
