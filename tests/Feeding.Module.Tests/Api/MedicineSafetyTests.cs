using Feeding.Contracts.V1;
using Feeding.Module.Tests.Web;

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
}
