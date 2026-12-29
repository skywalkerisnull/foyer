using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Feeding.Contracts.V1;
using Google.Protobuf.WellKnownTypes;
using Npgsql;

namespace Feeding.Module.Tests.Api;

/// <summary>A medicine is the household's. Whether a child is given it, and any limits of their own, are that child's.</summary>
public class ChildsMedicinesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static Medicine Of(string name, int hours = 4) => new() { Name = name, IntervalHours = hours, MaxDoses = 4, PeriodHours = 24, Active = true };
    private static Task<Medicine> ForAsync(HttpClient api, int id, int baby) => api.GetAsync<Medicine>($"medicines/{id}?baby_id={baby}");
    private static Task<GetDoseCheckResponse> CheckAsync(HttpClient api, int id, int baby) => api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={id}&baby_id={baby}");

    [Fact]
    public async Task One_childs_doses_and_limits_leave_the_others_as_they_were()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var id = (await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Panadol"))).Id;
        await api.PostAsync<Dose>($"doses?baby_id={second}", new Dose { MedicineId = id, Time = Rest.Ago(3) });
        var before = await ForAsync(api, id, second);
        Assert.Equal((MedicineState.Waiting, 1), (before.Status.State, before.Status.DosesInPeriod));

        // A dose for one.
        Assert.Equal(MedicineState.Safe, (await ForAsync(api, id, 1)).Status.State);
        await api.PostAsync<Dose>("doses?only_if_due=true&baby_id=1", new Dose { MedicineId = id, Time = Rest.Ago(1) });
        Assert.Equal(before, await ForAsync(api, id, second));

        // Limits a doctor gave for the first alone: longer between, and fewer.
        var theirs = await ForAsync(api, id, 1);
        theirs.ForBaby.IntervalHours = 6;
        (theirs.ForBaby.MaxDoses, theirs.ForBaby.PeriodHours, theirs.ForBaby.Notes) = (1, 48, "As Dr Invented said");
        theirs = await api.PutAsync<Medicine>($"medicines/{id}?baby_id=1", theirs);
        Assert.Equal((4, 4, 24), (theirs.IntervalHours, theirs.MaxDoses, theirs.PeriodHours));
        Assert.Equal(new MedicineLimits { IntervalHours = 6, MaxDoses = 1, PeriodHours = 48 }, theirs.ForBaby.Limits);
        Assert.Equal((MedicineState.MaxReached, 1), (theirs.Status.State, theirs.Status.DosesInPeriod));
        Assert.Equal(theirs.Status.LastDoseTime.ToDateTime().AddHours(48), theirs.Status.NextDoseTime.ToDateTime());
        Assert.Equal(before, await ForAsync(api, id, second));
        foreach (var (baby, state) in new[] { (1, MedicineState.MaxReached), (second, MedicineState.Waiting) })
        {
            Assert.Equal(state, Assert.Single((await api.GetAsync<GetTodayResponse>($"today?time_zone=UTC&baby_id={baby}")).Medicines).Status.State);
            Assert.Equal(state, Assert.Single((await api.GetAsync<ListMedicinesResponse>($"medicines?baby_id={baby}")).Medicines).Status.State);
        }

        // Five hours after the last is too soon for one of them only, and says by which limits.
        var later = Uri.EscapeDataString(DateTime.UtcNow.AddMinutes(-1).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
        await api.SendAsync<DeleteDoseResponse>(HttpMethod.Delete, $"doses/{(await api.GetAsync<ListDosesResponse>("doses?baby_id=1")).Doses.Single().Id}?baby_id=1");
        foreach (var baby in (int[])[1, second]) await api.PostAsync<Dose>($"doses?baby_id={baby}", new Dose { MedicineId = id, Time = Rest.Ago(baby == 1 ? 5 : 7.5) });
        var (one, other) = (await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={id}&time={later}&baby_id=1"), await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={id}&time={later}&baby_id={second}"));
        Assert.Equal((false, true, 2, 6), (one.Fine, one.NearTime is not null, one.Given, one.Medicine.ForBaby.Limits.IntervalHours));
        Assert.Equal(4, other.Medicine.ForBaby.Limits.IntervalHours);
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Post, "doses?only_if_due=true&baby_id=1", new Dose { MedicineId = id })).Keys);
    }

    /// <summary>What's fine for one may be wrong for another.</summary>
    [Fact]
    public async Task It_isnt_offered_for_a_child_until_someone_says_they_have_it()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (second, third) = (await ChildrenTests.SecondAsync(api), await ChildrenTests.SecondAsync(api, "Third"));
        var made = await api.PostAsync<Medicine>($"medicines?baby_id={second}&also_baby_ids={third}", Of("Panadol"));
        Assert.Equal((true, true), (made.Active, made.ForBaby.Said));
        foreach (var (baby, has) in new[] { (1, false), (second, true), (third, true) })
        {
            var medicine = Assert.Single((await api.GetAsync<ListMedicinesResponse>($"medicines?baby_id={baby}")).Medicines);
            // It says nothing of when it may be given to one who hasn't got it.
            Assert.Equal((has, has, has), (medicine.Active, medicine.ForBaby.Said, medicine.Status is not null));
            Assert.Equal(has ? 1 : 0, (await api.GetAsync<GetTodayResponse>($"today?time_zone=UTC&baby_id={baby}")).Medicines.Count);
            var check = await CheckAsync(api, made.Id, baby);
            Assert.Equal((has, !has), (check.Fine, check.Unsaid));
        }

        // Whoever asks first is refused. What was given all the same is recorded, and says nothing about whether they have it.
        Assert.Equal(["only_if_due"], (await api.RefusedAsync(HttpMethod.Post, "doses?only_if_due=true&baby_id=1", new Dose { MedicineId = made.Id })).Keys);
        await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = made.Id, Time = Rest.Ago(1) });
        var unsaid = await ForAsync(api, made.Id, 1);
        Assert.Equal((false, false), (unsaid.Active, unsaid.ForBaby.Said));
        // Nor does changing its name from their page.
        unsaid.Name = "Paracetamol";
        unsaid = await api.PutAsync<Medicine>($"medicines/{made.Id}?baby_id=1", unsaid);
        Assert.Equal((false, false, "Paracetamol"), (unsaid.Active, unsaid.ForBaby.Said, (await ForAsync(api, made.Id, second)).Name));
        // Once someone says, what was given counts.
        unsaid.Active = true;
        var said = await api.PutAsync<Medicine>($"medicines/{made.Id}?baby_id=1", unsaid);
        Assert.Equal((true, true, MedicineState.Waiting), (said.Active, said.ForBaby.Said, said.Status.State));
        Assert.Equal(MedicineState.Safe, (await ForAsync(api, made.Id, second)).Status.State);
        // One that isn't a child here.
        Assert.Equal(["also_baby_ids"], (await api.RefusedAsync(HttpMethod.Post, "medicines?baby_id=1&also_baby_ids=99", Of("Nurofen"))).Keys);
        Assert.Single((await api.GetAsync<ListMedicinesResponse>("medicines?baby_id=1")).Medicines);
        // Added again for one it isn't said of, it's already here.
        await api.PostAsync<Medicine>("medicines?baby_id=1", Of("Iron"));
        Assert.Contains("this child", (await api.RefusedAsync(HttpMethod.Post, $"medicines?baby_id={second}", Of("iron")))["name"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopping_it_is_for_one_child_and_changing_or_deleting_it_is_for_all()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var id = (await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Panadol"))).Id;
        var (mine, theirs) = (await ForAsync(api, id, 1), await ForAsync(api, id, second));
        var stale = mine.Clone();
        mine.Active = false;
        mine = await api.PutAsync<Medicine>($"medicines/{id}?baby_id=1", mine);
        Assert.Equal((false, true), (mine.Active, mine.ForBaby.Said));
        Assert.Empty((await api.GetAsync<GetTodayResponse>("today?time_zone=UTC&baby_id=1")).Medicines);
        // Not a thing of the other's has changed, so what's open for them can still be saved. The same child's can't.
        Assert.Equal(theirs, await ForAsync(api, id, second));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"medicines/{id}?baby_id=1", stale));
        theirs.IntervalHours = 5;
        theirs = await api.PutAsync<Medicine>($"medicines/{id}?baby_id={second}", theirs);
        Assert.Equal((5, true), (theirs.IntervalHours, theirs.Active));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"medicines/{id}?baby_id=1", mine));
        mine = await ForAsync(api, id, 1);
        Assert.Equal((5, 5, false), (mine.IntervalHours, mine.ForBaby.Limits.IntervalHours, mine.Active));

        // Gone for both, and back as each had it.
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{id}");
        foreach (var baby in (int[])[1, second]) Assert.Empty((await api.GetAsync<ListMedicinesResponse>($"medicines?baby_id={baby}")).Medicines);
        await api.PostAsync<Medicine>($"medicines/{id}:restore?baby_id=1");
        Assert.Equal((false, true), ((await ForAsync(api, id, 1)).Active, (await ForAsync(api, id, second)).Active));
    }

    /// <summary>An app from before there were several knows nothing of a child's own limits, so it can't take them away.</summary>
    [Fact]
    public async Task A_change_that_doesnt_mention_a_childs_own_limits_leaves_them()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await ChildrenTests.SecondAsync(api);
        var made = await api.PostAsync<Medicine>("medicines?baby_id=1", Of("Panadol"));
        made.ForBaby.IntervalHours = 8;
        made = await api.PutAsync<Medicine>($"medicines/{made.Id}?baby_id=1", made);
        Assert.Equal((4, 8, 4), (made.IntervalHours, made.ForBaby.Limits.IntervalHours, made.ForBaby.Limits.MaxDoses));
        made.ForBaby = null;
        (made.IntervalHours, made.Active) = (5, false);
        made = await api.PutAsync<Medicine>($"medicines/{made.Id}?baby_id=1", made);
        Assert.Equal((5, 8, false), (made.IntervalHours, made.ForBaby.Limits.IntervalHours, made.Active));
        // Emptied, the usual holds again.
        made.ForBaby = new();
        made = await api.PutAsync<Medicine>($"medicines/{made.Id}?baby_id=1", made);
        Assert.Equal((false, 5), (made.ForBaby.HasIntervalHours, made.ForBaby.Limits.IntervalHours));

        made.ForBaby = new() { IntervalHours = 0, MaxDoses = 3, Notes = new string('x', 501) };
        Assert.Equal(["for_baby.interval_hours", "for_baby.notes", "for_baby.period_hours"], (await api.RefusedAsync(HttpMethod.Put, $"medicines/{made.Id}?baby_id=1", made)).Keys.Order());
    }

    /// <summary>The version before knows only the medicine's own, and going back to it is safe while there's one child: a longer wait would become the usual one again.</summary>
    [Fact]
    public async Task While_theres_one_child_the_limits_are_the_medicines()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var made = await api.PostAsync<Medicine>("medicines", Of("Panadol"));
        async Task<Dictionary<string, string>> RefusedAsync(Action<MedicineForBaby> set)
        {
            var sent = made.Clone();
            set(sent.ForBaby);
            return await api.RefusedAsync(HttpMethod.Put, $"medicines/{made.Id}", sent);
        }

        Assert.Contains("usual", (await RefusedAsync(o => o.IntervalHours = 8))["for_baby.interval_hours"], StringComparison.Ordinal);
        Assert.Equal(["for_baby.max_doses"], (await RefusedAsync(o => (o.MaxDoses, o.PeriodHours) = (2, 24))).Keys);
        Assert.Equal(["for_baby.notes"], (await RefusedAsync(o => o.Notes = "Half")).Keys);
        var other = Of("Nurofen", 6);
        other.ForBaby = new() { IntervalHours = 8 };
        Assert.Equal(["for_baby.interval_hours"], (await api.RefusedAsync(HttpMethod.Post, "medicines", other)).Keys);
        // The rest is changed as ever.
        made.IntervalHours = 8;
        made = await api.PutAsync<Medicine>($"medicines/{made.Id}", made);
        Assert.Equal(8, made.ForBaby.Limits.IntervalHours);
        // With a second there's no going back, and one who's deleted again counts.
        var second = await ChildrenTests.SecondAsync(api);
        made.ForBaby.IntervalHours = 10;
        made = await api.PutAsync<Medicine>($"medicines/{made.Id}?baby_id=1", made);
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, $"babies/{second}");
        made.ForBaby.IntervalHours = 12;
        Assert.Equal(12, (await api.PutAsync<Medicine>($"medicines/{made.Id}", made)).ForBaby.Limits.IntervalHours);
    }

    [Fact]
    public async Task Vitamin_d_and_the_chart_go_by_the_childs_own()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var drops = await api.PostAsync<Medicine>("medicines?baby_id=1", Of("Vitamin D", 20));
        async Task<GetVitaminDResponse> VitaminDAsync(int baby) => await api.GetAsync<GetVitaminDResponse>($"vitamin-d?time_zone=UTC&baby_id={baby}");
        Assert.Equal([drops.Id], (await VitaminDAsync(1)).MedicineIds);
        var theirs = await VitaminDAsync(second);
        Assert.Empty(theirs.MedicineIds);
        Assert.Equal([drops.Id], theirs.UnsaidMedicineIds);

        // Ticked on a feed it's checked by each child's limits.
        drops.ForBaby.IntervalHours = 2;
        await api.PutAsync<Medicine>($"medicines/{drops.Id}?baby_id=1", drops);
        foreach (var baby in (int[])[1, second])
        {
            await api.PostAsync<Feed>($"feeds?baby_id={baby}", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(3) });
            Assert.Equal(baby == 1, (await api.GetAsync<GetDoseCheckResponse>($"doses:check?vitamin_d=true&baby_id={baby}")).Fine);
        }

        var panadol = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Panadol"));
        (panadol.ForBaby.MaxDoses, panadol.ForBaby.PeriodHours) = (2, 12);
        await api.PutAsync<Medicine>($"medicines/{panadol.Id}?baby_id=1", panadol);
        var today = DateTime.UtcNow;
        foreach (var (baby, most, hours) in new[] { (1, 2, 12), (second, 4, 24) })
        {
            await api.PostAsync<Dose>($"doses?baby_id={baby}", new Dose { MedicineId = panadol.Id });
            var drawn = Assert.Single((await api.GetAsync<ListDoseDaysResponse>($"charts/doses?first={today:yyyy-MM-dd}&last={today.AddDays(1):yyyy-MM-dd}&time_zone=UTC&baby_id={baby}")).Medicines);
            Assert.Equal((most, hours), (drawn.MaxDoses, drawn.PeriodHours));
        }
    }

    [Fact]
    public async Task Which_medicines_a_child_has_goes_into_a_file_and_comes_back()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var id = (await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Panadol"))).Id;
        var iron = (await api.PostAsync<Medicine>("medicines?baby_id=1", Of("Iron"))).Id;
        var theirs = await ForAsync(api, id, second);
        (theirs.ForBaby.IntervalHours, theirs.ForBaby.Notes, theirs.Active) = (8, "Half", false);
        await api.PutAsync<Medicine>($"medicines/{id}?baby_id={second}", theirs);
        var file = JsonNode.Parse(await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC&baby_id=1", Ct))!;
        Assert.Equal([$"1 {id} True", $"1 {iron} True", $"{second} {id} False"], file["medicinesForBabies"]!.AsArray().Select(r => $"{(int)r!["BabyId"]!} {(int)r["MedicineId"]!} {(bool)r["Given"]!}").Order(StringComparer.Ordinal));

        // Into another household, where the medicine is known by its name alone, and only the chosen child's comes.
        await using var there = await FeedingApp.StartAsync(containers);
        using var other = await there.ApiAsync();
        var spare = await ChildrenTests.SecondAsync(other, "Spare");
        await other.PostAsync<Medicine>($"medicines?baby_id={spare}", Of("Something else"));
        var here = (await other.PostAsync<Medicine>($"medicines?baby_id={spare}", Of(" PANADOL "))).Id;
        foreach (var row in file["babies"]!.AsArray().Where(b => (int)b!["Id"]! == 1).ToList()) row!["ClientId"] = Rest.NewId();
        var babies = (await other.GetAsync<ListBabiesResponse>("babies")).Babies;
        file["babies"]!.AsArray().Single(b => (int)b!["Id"]! == second)!["ClientId"] = babies.Single(b => b.Id == 1).ClientId;
        var brought = await BringAsync(other, file.ToJsonString(), 1);
        Assert.Contains(brought.Kinds, k => k is { Name: "Medicines given", Added: 1, AlreadyThere: 0 });
        var got = await ForAsync(other, here, 1);
        Assert.Equal((true, false, 8, "Half", 4), (got.ForBaby.Said, got.Active, got.ForBaby.IntervalHours, got.ForBaby.Notes, got.IntervalHours));
        // Said here already, a file doesn't change it.
        got.ForBaby.IntervalHours = 9;
        await other.PutAsync<Medicine>($"medicines/{here}?baby_id=1", got);
        Assert.Contains((await BringAsync(other, file.ToJsonString(), 1)).Kinds, k => k is { Name: "Medicines given", Added: 0, AlreadyThere: 1 });
        Assert.Equal(9, (await ForAsync(other, here, 1)).ForBaby.IntervalHours);
        Assert.Equal(4, (await ForAsync(other, here, spare)).ForBaby.Limits.IntervalHours);

        // Limits that can't be right aren't brought in.
        var bad = file.DeepClone();
        bad["medicinesForBabies"]!.AsArray().Single(r => (int)r!["BabyId"]! == second)!["IntervalHours"] = 0;
        await using var third = await FeedingApp.StartAsync(containers);
        using var last = await third.ApiAsync();
        bad["babies"]!.AsArray().Single(b => (int)b!["Id"]! == second)!["ClientId"] = (await last.GetAsync<Baby>("baby")).ClientId;
        await ChildrenTests.SecondAsync(last, "Spare");
        await last.PostAsync<Medicine>("medicines?baby_id=2", Of("Panadol"));
        Assert.Equal("Medicines given: Its limits can't be right", Problem(await BringAsync(last, bad.ToJsonString(), 1)));
        Assert.False(Assert.Single((await last.GetAsync<ListMedicinesResponse>("medicines?baby_id=1")).Medicines).ForBaby.Said);
    }

    private static string Problem(ImportRecordsResponse brought) => Assert.Single(brought.Problems) is var p ? $"{p.Table}: {p.Reason}" : "";

    /// <summary>What's wrong with one medicine doesn't keep the feeds out, or the other medicines.</summary>
    [Theory]
    [InlineData("a word for a number", "Medicines given 1: Something in it can't be read")]
    [InlineData("a medicine that can't be read", "Medicines 1: Something in it can't be read|Medicines given 1: Which medicine it is can't be told")]
    [InlineData("a number used twice", "Medicines given 1: Which medicine it is can't be told")]
    [InlineData("no such medicine", "Medicines given 1: Which medicine it is can't be told")]
    [InlineData("nothing at all", "Medicines given 1: Something in it can't be read")]
    public async Task One_bad_medicine_doesnt_keep_the_file_out(string how, string said)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        foreach (var name in (string[])["Panadol", "Iron"]) await api.PostAsync<Medicine>($"medicines?baby_id={second}", Of(name));
        var file = JsonNode.Parse("""
            {"feedingEntries":[{"DateTime":"2026-12-01T10:00:00Z","IsBF":true}],
             "medicines":[{"Id":7,"Name":"Panadol","IntervalHours":4},{"Id":8,"Name":"Iron","IntervalHours":24}],
             "medicinesForBabies":[{"Id":1,"MedicineId":7,"Given":true},{"Id":2,"MedicineId":8,"Given":true}]}
            """)!;
        var (medicines, given) = (file["medicines"]!.AsArray(), file["medicinesForBabies"]!.AsArray());
        switch (how)
        {
            case "a word for a number": given[0]!["MaxDosesPerPeriod"] = "four"; break;
            case "a medicine that can't be read": medicines[0]!["IntervalHours"] = "four"; break;
            case "a number used twice": medicines.Add(JsonNode.Parse("""{"Id":7,"Name":"Nurofen","IntervalHours":6}""")); break;
            case "no such medicine": given[0]!["MedicineId"] = 70; break;
            default: given[0] = null; break;
        }

        var brought = await BringAsync(api, file.ToJsonString(), 1);
        Assert.Equal([("Feeds and nappies", 1), ("Medicines given", 1)], brought.Kinds.Select(k => (k.Name, k.Added)));
        Assert.Equal(said.Split('|'), brought.Problems.Select(p => $"{p.Table} {p.Row}: {p.Reason}"));
        Assert.Equal(["Iron"], (await api.GetAsync<ListMedicinesResponse>("medicines?baby_id=1")).Medicines.Where(m => m.ForBaby.Said).Select(m => m.Name));
    }

    private static async Task<ImportRecordsResponse> BringAsync(HttpClient api, string file, int baby)
    {
        using var content = new StringContent(file, Encoding.UTF8, "application/json");
        using var response = await api.PostAsync($"feeding/v1/files:import?save=true&baby_id={baby}", content, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return Google.Protobuf.JsonParser.Default.Parse<ImportRecordsResponse>(text);
    }

    /// <summary>Which of them had it goes with the medicine, and holds nothing back. While a dose does, it stays, so that restoring it is as it was.</summary>
    [Fact]
    public async Task Who_had_it_is_cleared_out_with_the_medicine_and_not_before()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        var second = await ChildrenTests.SecondAsync(api);
        var (gone, held) = ((await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Gone"))).Id, (await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Held"))).Id);
        await api.PostAsync<Dose>($"doses?baby_id={second}", new Dose { MedicineId = held });
        foreach (var id in (int[])[gone, held]) await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{id}");
        await using var data = NpgsqlDataSource.Create(app.Tables);
        await using (var old = data.CreateCommand("UPDATE \"Medicines\" SET \"DeletedAt\" = now() - interval '40 days'")) await old.ExecuteNonQueryAsync(Ct);
        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        Assert.Equal((1, 1), kept.Kinds.Single(k => k.Name == "Medicines") is var m ? (m.Clearable, m.Held) : default);
        await api.PostAsync<ClearDeletedResponse>("files:clearDeleted", new ClearDeletedRequest { Confirm = "DELETE", DeletedBefore = kept.DeletedBefore });
        await using (var left = data.CreateCommand("SELECT string_agg(\"MedicineId\" || ' ' || \"BabyId\", ',' ORDER BY \"BabyId\") FROM \"MedicinesForBabies\"")) Assert.Equal($"{held} 1,{held} {second}", await left.ExecuteScalarAsync(Ct));
        await api.PostAsync<Medicine>($"medicines/{held}:restore?baby_id=1");
        Assert.True((await ForAsync(api, held, second)).Active);
    }

    /// <summary>A child added by mistake can still be deleted: what they were said to have isn't something that happened, and is there if they're restored.</summary>
    [Fact]
    public async Task What_a_child_was_said_to_have_doesnt_keep_them()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var id = (await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", Of("Panadol"))).Id;
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, $"babies/{second}");
        // Nobody can be said to have it who isn't here.
        Assert.Equal(["also_baby_ids"], (await api.RefusedAsync(HttpMethod.Post, $"medicines?also_baby_ids={second}", Of("Iron"))).Keys);
        await api.PostAsync<Baby>($"babies/{second}:restore");
        Assert.True((await ForAsync(api, id, second)).Active);
    }
}
