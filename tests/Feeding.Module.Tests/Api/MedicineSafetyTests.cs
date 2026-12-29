using Feeding.Contracts.V1;
using Feeding.Module.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

/// <summary>"May be given now" is acted on. Whatever makes it untrue is here.</summary>
public class MedicineSafetyTests(Containers containers)
{
    private static Medicine Of(string name, int hours = 4) => new() { Name = name, IntervalHours = hours, MaxDoses = 4, PeriodHours = 24, Active = true };

    private static async Task<MedicineStatus> StatusAsync(HttpClient api, int id) => (await api.GetAsync<Medicine>($"medicines/{id}")).Status;

    [Fact]
    public async Task One_deleted_and_added_again_is_the_same_medicine()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var first = await api.PostAsync<Medicine>("medicines", Of("Panadol"));
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = first.Id, Time = Rest.Ago(1) });
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{first.Id}");
        var again = await api.PostAsync<Medicine>("medicines", Of(" PANADOL "));
        Assert.Equal((MedicineState.Waiting, dose.Time, 1), (again.Status.State, again.Status.LastDoseTime, again.Status.DosesInPeriod));
        Assert.Equal(MedicineState.Waiting, Assert.Single((await api.GetAsync<GetTodayResponse>("today?time_zone=Australia/Sydney")).Medicines).Status.State);
        // Called something else since, it still is.
        again.Name = "Paracetamol";
        Assert.Equal(MedicineState.Waiting, (await api.PutAsync<Medicine>($"medicines/{again.Id}", again)).Status.State);
        // One of another name isn't, and one deleted by mistake is forgotten.
        Assert.Equal(MedicineState.Safe, (await api.PostAsync<Medicine>("medicines", Of("Nurofen"))).Status.State);
        await api.SendAsync<DeleteDoseResponse>(HttpMethod.Delete, $"doses/{dose.Id}");
        Assert.Equal(MedicineState.Safe, (await StatusAsync(api, again.Id)).State);
    }

    [Theory, InlineData("Panadol  Baby", "panadol baby"), InlineData("Panadol", "Panadol")]
    public async Task Two_added_at_the_same_moment_are_one(string one, string other)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var made = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => api.StatusAsync(HttpMethod.Post, "medicines", Of(i % 2 == 0 ? one : other))));
        Assert.Single(made, s => s == System.Net.HttpStatusCode.OK);
        Assert.Single((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines);
    }

    [Theory, InlineData("Vitamin D", true), InlineData("vit D3 drops", true), InlineData("Vitamin-D", true), InlineData("Vitamin C", false), InlineData("Dimetapp", false)]
    public async Task Vitamin_d_ticked_on_a_feed_is_a_dose_of_it(string name, bool counts)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", Of(name, 20));
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(2) });
        Assert.Equal(counts ? MedicineState.Waiting : MedicineState.Safe, (await StatusAsync(api, medicine.Id)).State);
        Assert.Equal(counts, !(await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={medicine.Id}")).Fine);
    }

    [Fact]
    public async Task A_vitamin_d_medicine_by_any_label_counts_as_todays()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var drops = await api.PostAsync<Medicine>("medicines", Of("Vitamin D3 drops", 20));
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id });
        Assert.True((await api.GetAsync<GetTodayResponse>("today?time_zone=Australia/Sydney")).VitaminD);
    }

    [Fact]
    public async Task One_given_every_two_days_isnt_free_after_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Iron", IntervalHours = 48, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(30) });
        Assert.Equal(MedicineState.Waiting, (await StatusAsync(api, medicine.Id)).State);
    }

    [Fact]
    public async Task Whoever_asks_first_is_told_why_not_and_what_happened_is_always_recorded()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", Of("Panadol"))).Id;
        const string IfDue = "doses?only_if_due=true";
        var first = await api.PostAsync<Dose>(IfDue, new Dose { MedicineId = id, Time = Rest.Ago(3), ClientId = Rest.NewId() });
        // Sent again, it isn't in its own way.
        Assert.Equal(first, await api.PostAsync<Dose>(IfDue, first));
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Post, IfDue, new Dose { MedicineId = id })).Keys);
        var check = await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={id}");
        Assert.Equal((false, first.Time.ToDateTime().ToString("HH:mm"), 0, "Panadol"), (check.Fine, check.NearTime.ToDateTime().ToString("HH:mm"), check.Given, check.Medicine.Name));
        // Put in late, and too near one given since.
        Assert.Single(await api.RefusedAsync(HttpMethod.Post, IfDue, new Dose { MedicineId = id, Time = Rest.Ago(5) }));
        await api.PostAsync<Dose>(IfDue, new Dose { MedicineId = id, Time = Rest.Ago(7) });
        await api.PostAsync<Dose>(IfDue, new Dose { MedicineId = id, Time = Rest.Ago(11) });
        await api.PostAsync<Dose>(IfDue, new Dose { MedicineId = id, Time = Rest.Ago(15) });
        // Far enough from the others, and still a fifth in 24 hours.
        Assert.Single(await api.RefusedAsync(HttpMethod.Post, IfDue, new Dose { MedicineId = id, Time = Rest.Ago(19) }));
        var fifth = await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(19), ClientId = Rest.NewId() });
        check = await api.GetAsync<GetDoseCheckResponse>($"doses:check?client_id={fifth.ClientId}");
        Assert.Equal((false, null, 5), (check.Fine, check.NearTime, check.Given));
        await api.PostAsync<Dose>(IfDue, new Dose { MedicineId = id, Time = Rest.Ago(48) });
    }

    [Fact]
    public async Task One_moved_too_near_another_is_told_why_not_and_isnt_in_its_own_way()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", Of("Panadol"))).Id;
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(9) });
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(2) });
        var at = $"doses/{dose.Id}?only_if_due=true";
        // An hour either way is only nearer to itself.
        dose.Time = Rest.Ago(3);
        dose = await api.PutAsync<Dose>(at, dose);
        dose.Time = Rest.Ago(7);
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Put, at, dose)).Keys);
        var check = await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={id}&but_id={dose.Id}&time={Uri.EscapeDataString(dose.Time.ToDateTime().ToString("O"))}");
        Assert.Equal((false, 0), (check.Fine, check.Given));
        Assert.NotNull(check.NearTime);
        // It was given then, whatever anyone thinks of it.
        dose = await api.PutAsync<Dose>($"doses/{dose.Id}", dose);
        // Too near already, and only its notes are changed.
        dose.Notes = "Half spat out";
        dose = await api.PutAsync<Dose>(at, dose);
        // To another medicine, that has one near.
        var other = (await api.PostAsync<Medicine>("medicines", Of("Nurofen"))).Id;
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = other, Time = Rest.Ago(6) });
        dose.MedicineId = other;
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Put, at, dose)).Keys);
    }

    [Fact]
    public async Task Two_parents_giving_it_at_once_arent_both_told_its_fine()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var other = await FeedingApp.StartAsync(containers, app.Database);
        using var one = await app.ApiAsync();
        using var two = await other.ApiAsync();
        var id = (await one.PostAsync<Medicine>("medicines", Of("Panadol"))).Id;
        var said = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => (i % 2 == 0 ? one : two).StatusAsync(HttpMethod.Post, "doses?only_if_due=true", new Dose { MedicineId = id, ClientId = Rest.NewId() })));
        Assert.Single(said, s => s == System.Net.HttpStatusCode.OK);
        Assert.Single((await one.GetAsync<ListDosesResponse>("doses")).Doses);
    }

    [Fact]
    public async Task It_may_be_given_at_the_minute_it_says()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", Of("Panadol"))).Id;
        var hour = DateTime.UtcNow.AddHours(-6);
        hour = new(hour.Year, hour.Month, hour.Day, hour.Hour, hour.Minute, 40, DateTimeKind.Utc);
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(hour) });
        await api.PostAsync<Dose>("doses?only_if_due=true", new Dose { MedicineId = id, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(hour.AddHours(4).AddSeconds(-40)) });
    }

    [Fact]
    public async Task One_given_long_ago_isnt_said_never_to_have_been()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", Of("Panadol"));
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(24 * 9) });
        var status = await StatusAsync(api, medicine.Id);
        Assert.Equal((MedicineState.Safe, dose.Time, 0), (status.State, status.LastDoseTime, status.DosesInPeriod));
        var browser = await app.SignInAsync("sam");
        using var answer = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", "panadol"));
        var found = Browsing.Words(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Medicine, last given", found);
        Assert.DoesNotContain("never given", found);
    }

    /// <summary>Phones' clocks differ, so a time a few minutes ahead is taken. It has to count at once.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task One_timed_a_few_minutes_ahead_counts_already(bool onAFeed)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", Of("Vitamin D"));
        var ahead = Rest.Ago(-4 / 60.0);
        if (onAFeed) await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = ahead });
        else await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = ahead });
        var status = await StatusAsync(api, medicine.Id);
        Assert.Equal((MedicineState.Waiting, ahead, ahead.ToDateTime().AddHours(4)), (status.State, status.LastDoseTime, status.NextDoseTime.ToDateTime()));
        Assert.Equal(MedicineState.Waiting, Assert.Single((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines).Status.State);
        Assert.Equal(MedicineState.Waiting, Assert.Single((await api.GetAsync<GetTodayResponse>("today?time_zone=UTC")).Medicines).Status.State);
    }

    [Fact]
    public async Task One_given_before_its_medicine_was_deleted_is_still_taken_when_it_arrives()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var first = await api.PostAsync<Medicine>("medicines", Of("Panadol"));
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{first.Id}");
        var again = await api.PostAsync<Medicine>("medicines", Of("Panadol"));
        // Whoever is still asking chooses one there is.
        Assert.Contains("medicine_id", await api.RefusedAsync(HttpMethod.Post, "doses?only_if_due=true", new Dose { MedicineId = first.Id }));
        Assert.Equal("Panadol", (await api.PostAsync<Dose>("doses", new Dose { MedicineId = first.Id, Time = Rest.Ago(1) })).MedicineName);
        Assert.Equal(MedicineState.Waiting, (await StatusAsync(api, again.Id)).State);
        Assert.Contains("medicine_id", await api.RefusedAsync(HttpMethod.Post, "doses", new Dose { MedicineId = 999 }));
    }

    [Fact]
    public async Task A_rename_doesnt_take_a_deleted_ones_doses()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var nurofen = await api.PostAsync<Medicine>("medicines", Of("Nurofen"));
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = nurofen.Id, Time = Rest.Ago(1) });
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{nurofen.Id}");
        var panadol = await api.PostAsync<Medicine>("medicines", Of("Panadol"));
        panadol.Name = " nurofen";
        Assert.Contains("change the medicine on", (await api.RefusedAsync(HttpMethod.Put, $"medicines/{panadol.Id}", panadol))["name"]);
        Assert.Equal(MedicineState.Safe, (await StatusAsync(api, panadol.Id)).State);
        Assert.Equal(MedicineState.Waiting, (await api.PostAsync<Medicine>("medicines", Of("Nurofen"))).Status.State);
        // A deleted one nothing was ever given of is in nobody's way, nor is one's own old name.
        var typo = await api.PostAsync<Medicine>("medicines", Of("Iron"));
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{typo.Id}");
        foreach (var name in (string[])["Iron", "Panadol"])
        {
            panadol.Name = name;
            panadol = await api.PutAsync<Medicine>($"medicines/{panadol.Id}", panadol);
        }
    }

    /// <summary>The tick is a dose, whichever way the feed, or a nappy changed at it, is put right.</summary>
    [Fact]
    public async Task Vitamin_d_on_a_feed_thats_changed_is_asked_about_too()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var drops = await api.PostAsync<Medicine>("medicines", Of("Vit D drops", 20));
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = Rest.Ago(48) });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(2) });
        var at = $"feeds/{feed.Id}?only_if_due=true";
        // An hour earlier is only nearer to itself, and its notes are nobody's dose.
        feed.Time = Rest.Ago(3);
        feed = await api.PutAsync<Feed>(at, feed);
        var moved = feed.Clone();
        moved.Time = Rest.Ago(40);
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Put, at, moved)).Keys);
        var check = await api.GetAsync<GetDoseCheckResponse>($"doses:check?vitamin_d=true&but_id={feed.Id}&time={Uri.EscapeDataString(Rest.Ago(4).ToDateTime().ToString("O"))}");
        Assert.True(check.Fine);

        var page = await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}");
        var then = DateTime.UtcNow.AddHours(-40);
        (string, string?)[] typed = [("date", $"{then:yyyy-MM-dd}"), ("time", $"{then:HH:mm}")];
        async Task<string> SaveAsync(string from, string form, params (string, string?)[] more)
        {
            using var answer = await browser.SubmitAsync(from, form, more);
            return await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        static string Sure(string html) => System.Text.RegularExpressions.Regex.Match(html, "name=\"sure\" value=\"([^\"]+)\"").Groups[1].Value;
        var asked = await SaveAsync(page, "log-feed", typed);
        Assert.Contains("Vitamin D: There's another dose at", Browsing.Words(asked), StringComparison.Ordinal);
        Assert.Contains("Nothing has been changed", Browsing.Words(asked), StringComparison.Ordinal);
        Assert.Equal(feed.Time, (await api.GetAsync<Feed>($"feeds/{feed.Id}")).Time);
        await SaveAsync(asked, "log-feed", ("sure", Sure(asked)));
        feed = await api.GetAsync<Feed>($"feeds/{feed.Id}");
        Assert.InRange((DateTime.UtcNow - feed.Time.ToDateTime()).TotalHours, 39.9, 40.1);
        // Too near already, and only its notes are changed.
        feed.Notes = "Sleepy";
        feed = await api.PutAsync<Feed>(at, feed);

        // Ticked on one that's recorded.
        var other = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(41) });
        other.VitaminD = true;
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Put, $"feeds/{other.Id}?only_if_due=true", other)).Keys);
        other.VitaminD = false;
        await api.PutAsync<Feed>($"feeds/{other.Id}?only_if_due=true", other);

        // The nappy of a visit moves the feed with it.
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<Feeding.Data.FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        var both = new Feeding.Models.FeedingEntry { BabyId = 1, DateTime = DateTime.UtcNow.AddHours(-1), IsBF = true, VitaminDAdministered = true, WetNappies = Feeding.Models.NappiesType.S };
        db.Add(both);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        asked = await SaveAsync(await browser.PageAsync($"/feeding/timeline/nappy/{both.Id}"), "log-nappy", typed);
        Assert.Contains("Vitamin D: There's another dose at", Browsing.Words(asked), StringComparison.Ordinal);
        await SaveAsync(asked, "log-nappy", ("sure", Sure(asked)));
        Assert.InRange((DateTime.UtcNow - (await api.GetAsync<Nappy>($"nappies/{both.Id}")).Time.ToDateTime()).TotalHours, 39.9, 40.1);
    }

    [Fact]
    public async Task Vitamin_d_on_a_feed_is_asked_about_as_the_medicine_is()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        const string IfDue = "feeds?only_if_due=true";
        // With no such medicine there's no rule to break.
        await api.PostAsync<Feed>(IfDue, new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(60) });
        await api.PostAsync<Feed>(IfDue, new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(59) });
        var drops = await api.PostAsync<Medicine>("medicines", Of("Vit D drops", 20));
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = Rest.Ago(1) });
        Assert.Contains("only_if_due", await api.RefusedAsync(HttpMethod.Post, IfDue, new Feed { Breast = true, VitaminD = true }));
        await api.PostAsync<Feed>(IfDue, new Feed { Breast = true });

        async Task<string> SaveAsync(string page, params (string, string?)[] typed)
        {
            using var answer = await browser.SubmitAsync(page, "log-feed", [("breast", "true"), ("vitamin_d", "true"), .. typed]);
            return await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        async Task<int> GivenAsync() => (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds.Count(f => f.VitaminD);
        static string Sure(string html) => System.Text.RegularExpressions.Regex.Match(html, "name=\"sure\" value=\"([^\"]+)\"").Groups[1].Value;
        var asked = await SaveAsync(await browser.PageAsync("/feeding/log/feed"));
        Assert.Contains("needs 20h between doses", Browsing.Words(asked));
        Assert.Equal(2, await GivenAsync());
        // The yes was to what was said, and not to another given since.
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = Rest.Ago(0.5) });
        var again = await SaveAsync(asked, ("sure", Sure(asked)));
        Assert.Contains("Nothing has been recorded", Browsing.Words(again));
        await SaveAsync(again, ("sure", Sure(again)));
        Assert.Equal(3, await GivenAsync());
        // Sent late, it's recorded, and said afterwards.
        var id = Rest.NewId();
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, ClientId = id });
        Assert.Contains("Vit D drops at", Browsing.Words(await browser.PageAsync($"/feeding/doses/late?id={id}")));
    }

    [Fact]
    public async Task Vitamin_d_given_only_on_a_feed_long_ago_was_still_given()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var drops = await api.PostAsync<Medicine>("medicines", Of("Vitamin D"));
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(24 * 9) });
        Assert.Equal(feed.Time, (await StatusAsync(api, drops.Id)).LastDoseTime);
    }
}
