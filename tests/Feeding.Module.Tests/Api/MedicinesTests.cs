using System.Net;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

public class MedicinesTests(Containers containers)
{
    private static Medicine Panadol => new() { Name = "Panadol", IntervalHours = 4, MaxDoses = 2, PeriodHours = 24, Active = true };

    [Fact]
    public async Task A_medicine_says_when_it_may_be_given_again()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", Panadol)).Id;
        async Task<MedicineStatus> StatusAsync() => Assert.Single((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines).Status;
        Assert.Equal(MedicineState.Safe, (await StatusAsync()).State);

        var first = await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(1), ClientId = Rest.NewId() });
        Assert.Equal("Panadol", first.MedicineName);
        var waiting = await StatusAsync();
        Assert.Equal((MedicineState.Waiting, first.Time.ToDateTime().AddHours(4)), (waiting.State, waiting.NextDoseTime.ToDateTime()));

        await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(22) });
        // The older dose leaves the period in two hours, but the interval still has three to run: the later of the two counts.
        var most = await StatusAsync();
        Assert.Equal((MedicineState.MaxReached, 2, first.Time.ToDateTime().AddHours(4)), (most.State, most.DosesInPeriod, most.NextDoseTime.ToDateTime()));
    }

    [Fact]
    public async Task One_sent_twice_is_added_once()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Medicine(Panadol) { ClientId = Rest.NewId() };
        var made = await api.PostAsync<Medicine>("medicines", sent);
        Assert.Equal(made.Id, (await api.PostAsync<Medicine>("medicines", sent)).Id);
        // Somebody else's of that name is still refused.
        Assert.Contains("name", await api.RefusedAsync(HttpMethod.Post, "medicines", new Medicine(Panadol) { ClientId = Rest.NewId() }));
        Assert.Single((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines);
    }

    [Fact]
    public async Task Medicines_are_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var made = await api.PostAsync<Medicine>("medicines", Panadol);
        Assert.Contains("name", await api.RefusedAsync(HttpMethod.Post, "medicines", new Medicine { Name = " panadol ", IntervalHours = 4 }));
        Assert.Equal(["interval_hours", "name", "period_hours"], (await api.RefusedAsync(HttpMethod.Post, "medicines", new Medicine { MaxDoses = 4 })).Keys.Order());
        var stale = made.Clone();
        made.IntervalHours = 6;
        Assert.Equal(6, (await api.PutAsync<Medicine>($"medicines/{made.Id}", made)).IntervalHours);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"medicines/{made.Id}", stale));

        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id });
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{made.Id}");
        Assert.Empty((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines);
        // What was given is still on record, and still says what it was.
        Assert.Equal("Panadol", (await api.GetAsync<Dose>($"doses/{dose.Id}")).MedicineName);
        Assert.Equal(made.Id, (await api.PostAsync<Medicine>($"medicines/{made.Id}:restore")).Id);
    }

    [Fact]
    public async Task Doses_are_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", Panadol)).Id;
        var sent = new Dose { MedicineId = id, Time = Rest.Ago(3), Notes = "Half", ClientId = Rest.NewId() };
        var made = await api.PostAsync<Dose>("doses", sent);
        Assert.Equal(made, await api.PostAsync<Dose>("doses", sent));
        Assert.Equal(made, Assert.Single((await api.GetAsync<ListDosesResponse>($"doses?medicine_id={id}")).Doses));
        Assert.Empty((await api.GetAsync<ListDosesResponse>($"doses?medicine_id={id + 1}")).Doses);
        Assert.Equal(["medicine_id"], (await api.RefusedAsync(HttpMethod.Post, "doses", new Dose { MedicineId = 999 })).Keys);
        var stale = made.Clone();
        made.Notes = "Whole";
        Assert.Equal("Whole", (await api.PutAsync<Dose>($"doses/{made.Id}", made)).Notes);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"doses/{made.Id}", stale));
        await api.SendAsync<DeleteDoseResponse>(HttpMethod.Delete, $"doses/{made.Id}");
        Assert.Empty((await api.GetAsync<ListDosesResponse>("doses")).Doses);
        Assert.Equal(made.Id, (await api.PostAsync<Dose>($"doses/{made.Id}:restore")).Id);
    }
}
