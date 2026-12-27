using System.Net;
using System.Net.Http.Json;
using AngleSharp.Html.Dom;
using Foyer.Tests;

namespace Tablinum.IntegrationTests;

/// <summary>Two presses, two people, and pages left open: what's recorded stays right.</summary>
public class TogetherTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];
    private const string Changed = "Someone changed this while you had it open.";

    private static Func<IHtmlFormElement, bool> To(string end) => f => f.GetAttribute("action")?.EndsWith(end, StringComparison.Ordinal) == true;
    private static Func<IHtmlFormElement, bool> With(string field) => f => f.QuerySelector($"[name='{field}']") is not null;
    private static int Left(System.Text.Json.JsonElement all) => all.All("consumables").Single().GetProperty("left").GetInt32();

    [Theory, MemberData(nameof(Both))]
    public async Task A_job_whose_date_doesnt_move_is_still_finished_once(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var thing = await adult.ThingAsync();
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 9 })).Id();
        // Next due left empty: three months from today, and three months from today again once it's done.
        var job = await adult.PostItAsync("jobs", new { thingId = thing, name = "Clean it", schedule = new { every = new { count = 3, unit = "UNIT_MONTHS" } }, uses = new[] { new { consumableId = filter, amount = 1 } } });
        var three = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => adult.PostAsJsonAsync($"/tablinum/v1/jobs/{job.Id()}:finish", House.Finish(job), Ct)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], three.Select(a => a.StatusCode).Order());
        Assert.Single((await adult.GetItAsync("work")).All("work"));
        Assert.Equal(8, Left(await adult.GetItAsync("consumables")));

        // Done today already; pressed twice on the page, that's once more.
        var form = await alex.FormAsync($"/tablinum/things/{thing}", To("/done"));
        await form.PostAsync();
        Assert.Contains("error=done", (await form.PostAsync()).Headers.Location!.OriginalString);
        Assert.Equal(2, (await adult.GetItAsync("work")).All("work").Length);
        Assert.Equal(7, Left(await adult.GetItAsync("consumables")));
        // The longer form too.
        form = await alex.FormAsync($"/tablinum/upkeep/{job.Id()}", With("Finish.Note"));
        await form.PostAsync();
        Assert.Contains("already said this is done", (await form.AgainAsync(await form.PostAsync(), "Finish.Note")).Words);
        Assert.Equal(6, Left(await adult.GetItAsync("consumables")));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_old_edit_page_undoes_nothing(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var thing = await adult.ThingAsync();
        var job = await adult.JobAsync(thing);
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 9 })).Id();
        var trade = (await adult.PostItAsync("trades", new { name = "Pip", phone = "07 5550 0100" })).Id();
        var pages = new Dictionary<string, PageForm>
        {
            ["job"] = await alex.FormAsync($"/tablinum/upkeep/{job.Id()}/edit", With("Form.Name")),
            ["thing"] = await alex.FormAsync($"/tablinum/things/{thing}/edit", With("Form.Name")),
            ["consumable"] = await alex.FormAsync($"/tablinum/consumables/{filter}", With("Form.Name")),
            ["trade"] = await alex.FormAsync($"/tablinum/trades/{trade}", With("Form.Name")),
        };
        // Meanwhile: finished, moved, counted, and given another number.
        await adult.PostItAsync($"jobs/{job.Id()}:finish", House.Finish(job));
        var next = (await adult.GetItAsync($"jobs/{job.Id()}")).Say("nextDue");
        await adult.PutItAsync($"things/{thing}", new { name = "Dishwasher", place = "Laundry" });
        await adult.PostItAsync($"consumables/{filter}:count", new { left = 4 });
        await adult.PutItAsync($"trades/{trade}", new { name = "Pip", phone = "07 5550 0199" });

        foreach (var (what, form) in pages.ToList())
        {
            form["Form.Name"] = "Typed here";
            var again = await form.AgainAsync(await form.PostAsync(), "Form.Name");
            Assert.True(again.Words.Contains(Changed, StringComparison.Ordinal), what);
            Assert.Equal("Typed here", again["Form.Name"]);
            pages[what] = again;
        }

        Assert.Equal(("Clean the filter", next), ((await adult.GetItAsync($"jobs/{job.Id()}")).Say("name"), (await adult.GetItAsync($"jobs/{job.Id()}")).Say("nextDue")));
        Assert.Equal("Laundry", (await adult.GetItAsync($"things/{thing}")).Say("place"));
        Assert.Equal(4, Left(await adult.GetItAsync("consumables")));
        Assert.Equal("07 5550 0199", (await adult.GetItAsync("trades")).All("trades").Single().Say("phone"));

        // It says what's there now, and saving again is meant. What nobody typed doesn't go back to how it was.
        Assert.Contains("Laundry", pages["thing"].Words);
        Assert.Contains("07 5550 0199", pages["trade"].Words);
        foreach (var form in pages.Values) (await form.PostAsync()).Is(HttpStatusCode.Redirect);
        Assert.Equal(("Typed here", next), ((await adult.GetItAsync($"jobs/{job.Id()}")).Say("name"), (await adult.GetItAsync($"jobs/{job.Id()}")).Say("nextDue")));
        Assert.Equal(4, Left(await adult.GetItAsync("consumables")));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task The_same_form_sent_twice_is_kept_once(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var thing = await adult.ThingAsync();
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 3 })).Id();
        await adult.JobAsync(thing, uses: [new { consumableId = filter, amount = 10 }]);

        var bought = await alex.FormAsync("/tablinum/consumables", With("bought"));
        await Task.WhenAll(bought.PostAsync(), bought.PostAsync());
        (await bought.PostAsync()).Is(HttpStatusCode.Redirect);
        Assert.Equal(10, Left(await adult.GetItAsync("consumables")));

        var repair = await alex.FormAsync($"/tablinum/things/{thing}", With("Record.What"));
        repair["Record.What"] = "New hose";
        await Task.WhenAll(repair.PostAsync(), repair.PostAsync());
        Assert.Single((await adult.GetItAsync("work")).All("work"));
        // Gone back to and used for something else: refused rather than lost, and the next press records it.
        repair["Record.What"] = "New tap";
        var again = await repair.AgainAsync(await repair.PostAsync(), "Record.What");
        Assert.Contains("already saved", again.Words);
        Assert.Equal("New tap", again["Record.What"]);
        (await again.PostAsync()).Is(HttpStatusCode.Redirect);
        Assert.Equal(2, (await adult.GetItAsync("work")).All("work").Length);

        var paper = await alex.FormAsync($"/tablinum/things/{thing}", With("Paper.Name"));
        await Task.WhenAll(paper.PostAsync(("file", House.Pdf)), paper.PostAsync(("file", House.Pdf)));
        Assert.Single((await adult.GetItAsync("papers")).All("papers"));
        Assert.Contains("already saved", (await paper.AgainAsync(await paper.PostAsync(("file", House.Png)), "Paper.Name")).Words);
    }

    [Fact]
    public async Task Records_taken_back_in_any_order_leave_the_dates_of_those_that_stay()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var thing = await adult.ThingAsync();
        var job = await adult.JobAsync(thing, due: -20);
        async Task<string> FinishAsync(int day) => (await adult.PostItAsync($"jobs/{job.Id()}:finish", House.Finish(await adult.GetItAsync($"jobs/{job.Id()}"), House.In(day)))).GetProperty("work").Id();
        async Task<(string, string)> DatesAsync() => await adult.GetItAsync($"jobs/{job.Id()}") is var j ? (j.Say("lastDone"), j.Say("nextDue")) : default;
        string Months(int day) => House.Iso(House.Today.AddDays(day).AddMonths(3));

        // The older one first, then the newer: as if neither had been.
        var (first, second) = (await FinishAsync(-10), await FinishAsync(-1));
        await adult.DeleteItAsync($"work/{first}");
        Assert.Equal((House.In(-1), Months(-1)), await DatesAsync());
        await adult.DeleteItAsync($"work/{second}");
        Assert.Equal(("", House.In(-20)), await DatesAsync());

        // Put off since: that date is somebody's choice and stays, and when it was last done is right.
        first = await FinishAsync(-10);
        second = await FinishAsync(-1);
        var now = System.Text.Json.Nodes.JsonNode.Parse((await adult.GetItAsync($"jobs/{job.Id()}")).ToString())!;
        now["nextDue"] = House.In(200);
        await adult.PutItAsync($"jobs/{job.Id()}", now);
        await adult.DeleteItAsync($"work/{second}");
        Assert.Equal((House.In(-10), House.In(200)), await DatesAsync());
        await adult.DeleteItAsync($"work/{first}");
        Assert.Equal(("", House.In(200)), await DatesAsync());
    }

    [Fact]
    public async Task Writing_down_an_older_time_skips_nothing()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var on = House.Today.AddDays(-2);
        var job = await adult.JobAsync(await adult.ThingAsync(), due: -2, schedule: new { yearly = new { month = on.Month, day = on.Day } });
        var next = (await adult.PostItAsync($"jobs/{job.Id()}:finish", House.Finish(job))).GetProperty("job");
        Assert.Equal(on.Year + 1, int.Parse(next.Say("nextDue")[..4], System.Globalization.CultureInfo.InvariantCulture));
        var after = (await adult.PostItAsync($"jobs/{job.Id()}:finish", House.Finish(next, House.In(-300)))).GetProperty("job");
        Assert.Equal((next.Say("nextDue"), House.In(0)), (after.Say("nextDue"), after.Say("lastDone")));
    }

    [Fact]
    public async Task Deleting_a_thing_while_its_job_is_finished_is_one_or_the_other()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        for (var round = 0; round < 25; round++)
        {
            var thing = await adult.ThingAsync($"Thing {round}");
            var filter = (await adult.PostItAsync("consumables", new { name = $"Filter {round}", left = 9 })).Id();
            var jobs = await Task.WhenAll(Enumerable.Range(0, 4).Select(n => adult.JobAsync(thing, $"Job {n}", uses: [new { consumableId = filter, amount = 1 }])));
            var old = await adult.PostItAsync($"jobs/{jobs[3].Id()}:finish", House.Finish(jobs[3]));
            var all = await Task.WhenAll(
            [
                .. jobs[..3].Select(j => adult.PostAsJsonAsync($"/tablinum/v1/jobs/{j.Id()}:finish", House.Finish(j), Ct)),
                adult.DeleteAsync($"/tablinum/v1/work/{old.GetProperty("work").Id()}", Ct),
                adult.PostAsJsonAsync("/tablinum/v1/work", new { thingId = thing, what = "Looked at" }, Ct),
                adult.DeleteAsync($"/tablinum/v1/things/{thing}", Ct),
                adult.DeleteAsync($"/tablinum/v1/consumables/{filter}", Ct),
            ]);
            Assert.All(all, a => Assert.True((int)a.StatusCode < 500, $"{a.RequestMessage!.Method} {a.RequestMessage.RequestUri!.AbsolutePath}: {(int)a.StatusCode}"));
            await adult.GetItAsync($"things/{thing}", 404);
        }
    }

    [Theory]
    [InlineData("1e3"), InlineData(""), InlineData("1,500"), InlineData("-1"), InlineData("10000"), InlineData("2.5")]
    public async Task A_count_that_isnt_one_says_so(string typed)
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        await adult.PostItAsync("consumables", new { name = "Filter", left = 3 });
        var form = await alex.FormAsync("/tablinum/consumables", With("left"));
        form["left"] = typed;
        var answer = await form.PostAsync();
        answer.Is(HttpStatusCode.Redirect);
        var page = await alex.FormAsync(answer.Headers.Location!.OriginalString, With("left"));
        Assert.Contains("Enter a whole number from 0 to 9999", page.Words);
        Assert.Equal(3, Left(await adult.GetItAsync("consumables")));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_file_far_too_big_gets_a_page_that_says_so(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var thing = await adult.ThingAsync();
        foreach (var megabytes in (int[])[12, 40])
        {
            var form = await alex.FormAsync($"/tablinum/things/{thing}", With("Paper.Name"));
            using var answer = await form.PostAsync(("file", new byte[megabytes * 1024 * 1024]));
            var words = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(words.Contains("too big", StringComparison.Ordinal) || words.Contains("bigger than 10 MB", StringComparison.Ordinal), $"{megabytes} MB: {(int)answer.StatusCode} {words.Length} long");
            Assert.Contains("id=\"switcher\"", words);
        }
    }

    [Fact]
    public async Task Eight_at_once_all_arrive()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var thing = await adult.ThingAsync();
        var big = new byte[10 * 1024 * 1024];
        House.Pdf.CopyTo(big, 0);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(n => adult.PaperAsync(thing, content: big, name: $"Paper {n}")));
        Assert.Equal(8, (await adult.GetItAsync("papers")).All("papers").Length);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_refused_form_still_knows_what_it_was_opened_on(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var job = await adult.JobAsync(await adult.ThingAsync());
        var form = await alex.FormAsync($"/tablinum/upkeep/{job.Id()}", With("Finish.Note"));
        await adult.PostItAsync($"jobs/{job.Id()}:finish", House.Finish(job));

        // Refused for its cost, with the cost put right it's still about the time somebody else did.
        form["Finish.Cost"] = "38,50";
        var again = await form.AgainAsync(await form.PostAsync(), "Finish.Note");
        Assert.Contains("point before any cents", again.Words);
        again["Finish.Cost"] = "38.50";
        var told = await again.AgainAsync(await again.PostAsync(), "Finish.Note");
        Assert.Contains("already said this is done", told.Words);
        Assert.Single((await adult.GetItAsync("work")).All("work"));

        // The short button beside it goes by the same.
        form = await alex.FormAsync($"/tablinum/upkeep/{job.Id()}", With("Finish.Note"));
        await adult.PostItAsync($"jobs/{job.Id()}:finish", House.Finish(await adult.GetItAsync($"jobs/{job.Id()}")));
        form["Finish.Cost"] = "38,50";
        var button = await PageForm.ReadAsync(alex, "", await form.PostAsync(), To("/done"));
        Assert.Contains("error=done", (await button.PostAsync()).Headers.Location!.OriginalString);
        Assert.Equal(2, (await adult.GetItAsync("work")).All("work").Length);

        // Told, and meant: that's another time.
        (await told.PostAsync()).Is(HttpStatusCode.OK);
        told = await told.AgainAsync(await told.PostAsync(), "Finish.Note");
        (await told.PostAsync()).Is(HttpStatusCode.Redirect);
        Assert.Equal(3, (await adult.GetItAsync("work")).All("work").Length);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_slow_upload_holds_nobody_else_up(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var thing = await adult.ThingAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<HttpResponseMessage> SlowAsync() => adult.PostAsync($"/tablinum/v1/things/{thing}/papers", new Trickle(), stop.Token);
        var slow = new[] { SlowAsync(), SlowAsync() };
        await Task.Delay(1000, Ct);
        var paper = await alex.FormAsync($"/tablinum/things/{thing}", With("Paper.Name"));
        (await paper.PostAsync(("file", House.Pdf)).WaitAsync(TimeSpan.FromSeconds(5), Ct)).Is(HttpStatusCode.Redirect);
        Assert.Single((await adult.GetItAsync("papers")).All("papers"));

        // And each is let go of before long.
        await Task.WhenAny(slow).WaitAsync(TimeSpan.FromSeconds(25), Ct);
        await stop.CancelAsync();
        foreach (var one in slow) await one.ContinueWith(t => t.Exception, TaskScheduler.Default);
    }

    /// <summary>Ten megabytes, 800 bytes a second.</summary>
    private sealed class Trickle : HttpContent
    {
        public Trickle() => Headers.ContentType = new("application/json");
        protected override bool TryComputeLength(out long length) => (length = 10_000_000) > 0;
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await stream.WriteAsync("{\"content\":\""u8.ToArray(), ct);
            while (true)
            {
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(new string('A', 800)), ct);
                await stream.FlushAsync(ct);
                await Task.Delay(1000, ct);
            }
        }
    }

    [Fact]
    public async Task Taken_back_after_the_schedule_changed_only_a_chosen_date_stays()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var thing = await adult.ThingAsync();
        async Task<string> FinishAsync(string job, int day) => (await adult.PostItAsync($"jobs/{job}:finish", House.Finish(await adult.GetItAsync($"jobs/{job}"), House.In(day)))).GetProperty("work").Id();
        async Task YearlyAsync(string job)
        {
            var now = System.Text.Json.Nodes.JsonNode.Parse((await adult.GetItAsync($"jobs/{job}")).ToString())!;
            now["schedule"] = new System.Text.Json.Nodes.JsonObject { ["every"] = new System.Text.Json.Nodes.JsonObject { ["count"] = 12, ["unit"] = "UNIT_MONTHS" } };
            await adult.PutItAsync($"jobs/{job}", now);
        }
        async Task<(string, string)> DatesAsync(string job) => await adult.GetItAsync($"jobs/{job}") is var j ? (j.Say("lastDone"), j.Say("nextDue")) : default;

        // Three days overdue, marked done by mistake, made yearly, taken back: overdue again.
        var overdue = (await adult.JobAsync(thing, due: -3)).Id();
        var mistake = await FinishAsync(overdue, 0);
        await YearlyAsync(overdue);
        await adult.DeleteItAsync($"work/{mistake}");
        Assert.Equal(("", House.In(-3)), await DatesAsync(overdue));

        // Done before that too: a year from then.
        var twice = (await adult.JobAsync(thing, due: -30)).Id();
        await FinishAsync(twice, -20);
        mistake = await FinishAsync(twice, 0);
        await YearlyAsync(twice);
        await adult.DeleteItAsync($"work/{mistake}");
        Assert.Equal((House.In(-20), House.Iso(House.Today.AddDays(-20).AddMonths(12))), await DatesAsync(twice));
    }

    [Fact]
    public async Task Deleting_a_trade_while_its_work_is_taken_back_is_never_a_failure()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 9 })).Id();
        var (job, trade, work) = await DoneAsync(await adult.ThingAsync(), new { consumableId = filter, amount = 1 });
        await using var db = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        // The newest record is kept where an old one was, so the trade's deletion comes to it before those it follows.
        await adult.DeleteItAsync($"work/{work[0]}");
        await using (var tidy = db.CreateCommand("VACUUM tablinum.work")) await tidy.ExecuteNonQueryAsync(Ct);
        await adult.PostItAsync($"jobs/{job}:finish", new { round = "5", tradeId = trade });

        // The undo is stopped half way, at what the job used, and the trade's deletion let catch up with it.
        await using var held = await db.OpenConnectionAsync(Ct);
        await using var transaction = await held.BeginTransactionAsync(Ct);
        await using (var hold = new Npgsql.NpgsqlCommand($"SELECT 1 FROM tablinum.consumables WHERE id = '{filter}' FOR UPDATE", held, transaction)) await hold.ExecuteNonQueryAsync(Ct);
        var undo = adult.DeleteAsync($"/tablinum/v1/work/{work[4]}", Ct);
        await Task.Delay(500, Ct);
        var gone = adult.DeleteAsync($"/tablinum/v1/trades/{trade}", Ct);
        await Task.Delay(500, Ct);
        await transaction.CommitAsync(Ct);
        (await undo).Is(HttpStatusCode.OK);
        (await gone).Is(HttpStatusCode.OK);

        // And with its job or its thing going at the same moment.
        for (var round = 0; round < 20; round++)
        {
            var thing = await adult.ThingAsync($"Thing {round}");
            (job, trade, work) = await DoneAsync(thing);
            var all = await Task.WhenAll(
                adult.DeleteAsync($"/tablinum/v1/work/{work[0]}", Ct),
                adult.DeleteAsync($"/tablinum/v1/trades/{trade}", Ct),
                adult.DeleteAsync(round % 2 == 0 ? $"/tablinum/v1/jobs/{job}" : $"/tablinum/v1/things/{thing}", Ct));
            Assert.All(all, a => Assert.True((int)a.StatusCode < 500, $"{round}: {a.RequestMessage!.Method} {a.RequestMessage.RequestUri!.AbsolutePath}: {(int)a.StatusCode}"));
        }

        async Task<(string, string, List<string>)> DoneAsync(string thing, params object[] uses)
        {
            var by = (await adult.PostItAsync("trades", new { name = "Pip" })).Id();
            var one = (await adult.JobAsync(thing, uses: uses)).Id();
            var done = new List<string>();
            for (var n = 0; n < 5; n++) done.Add((await adult.PostItAsync($"jobs/{one}:finish", new { round = $"{n}", doneOn = House.In(n - 20), tradeId = by })).GetProperty("work").Id());
            return (one, by, done);
        }
    }
}
