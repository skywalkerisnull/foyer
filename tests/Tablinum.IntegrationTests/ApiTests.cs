using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Foyer.Tests;

namespace Tablinum.IntegrationTests;

public class ApiTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    [Theory, MemberData(nameof(Both))]
    public async Task A_job_is_finished_once_and_moves_on(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await adult.MeAsync();
        var me = await child.MeAsync();
        var thing = await adult.ThingAsync();
        var filter = (await adult.PostItAsync("consumables", new { name = "Fine filter", size = "BW-60-F", left = 1 })).Id();
        var job = await adult.JobAsync(thing, uses: [new { consumableId = filter, amount = 1 }]);
        Assert.Equal(House.In(0), job.Say("nextDue"));

        // Two people at the same moment: one finishes it, the other hears so.
        var both = await Task.WhenAll(new[] { adult, child }.Select(who => who.PostAsJsonAsync($"/tablinum/v1/jobs/{job.Id()}:finish", new { round = "0" }, Ct)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], both.Select(b => b.StatusCode).Order());
        var after = await adult.GetItAsync($"jobs/{job.Id()}");
        Assert.Equal((House.Iso(House.Today.AddMonths(3)), House.In(0)), (after.Say("nextDue"), after.Say("lastDone")));
        var short_ = Assert.Single((await adult.GetItAsync("consumables")).All("consumables"));
        Assert.Equal(("0", "1", "Clean the filter"), (short_.Say("left"), short_.Say("shortBy"), short_.Say("neededFor")));

        // Taken back, everything's as it was.
        var work = Assert.Single((await adult.GetItAsync($"work?jobId={job.Id()}")).All("work"));
        await adult.DeleteItAsync($"work/{work.Id()}");
        after = await adult.GetItAsync($"jobs/{job.Id()}");
        Assert.Equal((House.In(0), ""), (after.Say("nextDue"), after.Say("lastDone")));
        Assert.Equal("1", (await adult.GetItAsync("consumables")).All("consumables")[0].Say("left"));

        // Said to have been done days ago, by somebody else.
        var done = await adult.PostItAsync($"jobs/{job.Id()}:finish", new { round = after.Say("round"), doneOn = House.In(-4), personId = me, note = "It was filthy", costCents = 1250 });
        Assert.Equal(House.Iso(House.Today.AddDays(-4).AddMonths(3)), done.GetProperty("job").Say("nextDue"));
        Assert.Equal(("It was filthy", "1250", me), (done.GetProperty("work").Say("note"), done.GetProperty("work").Say("costCents"), done.GetProperty("work").Say("personId")));
        Assert.NotEmpty((await adult.PostItAsync($"jobs/{job.Id()}:finish", new { round = done.GetProperty("job").Say("round"), doneOn = House.In(1) }, 400)).Wrong("doneOn"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_child_does_jobs_and_changes_nothing_else(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await adult.MeAsync();
        await child.MeAsync();
        var thing = await adult.ThingAsync();
        var job = await adult.JobAsync(thing);
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter", left = 1 })).Id();
        var trade = (await adult.PostItAsync("trades", new { name = "Pip's Plumbing", does = "Plumber", phone = "07 5550 0100" })).Id();
        var (manual, receipt) = (await adult.PaperAsync(thing), await adult.PaperAsync(thing, "RECEIPT"));
        var theirs = (await adult.PostItAsync("work", new { thingId = thing, what = "New hose", tradeId = trade, costCents = 24000 })).Id();

        await child.PostItAsync("things", new { name = "Mine" }, 403);
        await child.PutItAsync($"things/{thing}", new { name = "Mine" }, 403);
        await child.DeleteItAsync($"things/{thing}", 403);
        await child.PostItAsync($"things/{thing}/papers", new { content = House.Pdf }, 403);
        await child.DeleteItAsync($"papers/{manual}", 403);
        await child.PostItAsync("jobs", new { thingId = thing, name = "x" }, 403);
        await child.PutItAsync($"jobs/{job.Id()}", new { name = "x" }, 403);
        await child.DeleteItAsync($"jobs/{job.Id()}", 403);
        await child.PostItAsync("consumables", new { name = "x" }, 403);
        await child.PutItAsync($"consumables/{filter}", new { name = "x" }, 403);
        await child.DeleteItAsync($"consumables/{filter}", 403);
        await child.PostItAsync("trades", new { name = "x" }, 403);
        await child.PutItAsync($"trades/{trade}", new { name = "x" }, 403);
        await child.DeleteItAsync($"trades/{trade}", 403);
        // Somebody else's record isn't theirs to take back.
        await child.DeleteItAsync($"work/{theirs}", 403);

        // What it cost and its receipt aren't shown, wherever they'd be.
        Assert.Equal("0", (await child.GetItAsync("work")).All("work").Single().Say("costCents"));
        Assert.Equal("0", (await child.GetItAsync("trades")).All("trades").Single().Say("lastCostCents"));
        Assert.Equal("24000", (await adult.GetItAsync("trades")).All("trades").Single().Say("lastCostCents"));
        Assert.Equal([manual], (await child.GetItAsync("papers")).All("papers").Select(p => p.Id()));
        Assert.Equal([manual], (await child.GetItAsync($"things/{thing}")).All("papers").Select(p => p.Id()));
        await child.GetItAsync($"papers/{receipt}/file", 404);
        await adult.GetItAsync($"papers/{receipt}/file");

        await child.PostItAsync($"consumables/{filter}:count", new { bought = 2 });
        Assert.NotEmpty((await child.PostItAsync("work", new { thingId = thing, what = "Glued it", costCents = 5 }, 400)).Wrong("costCents"));
        var own = (await child.PostItAsync($"jobs/{job.Id()}:finish", new { round = "0" })).GetProperty("work");
        Assert.Equal("True", own.Say("canUndo"));
        await child.DeleteItAsync($"work/{own.Id()}");

        // Until an adult says so.
        (await adult.PatchAsJsonAsync($"/v1/people/{await child.MeAsync()}/access", new { changes = new Dictionary<string, bool> { ["tablinum.things"] = true, ["tablinum.done"] = false } }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await child.PostItAsync("things", new { name = "Fish tank" });
        await child.PostItAsync($"jobs/{job.Id()}:finish", new { }, 403);
        Assert.NotEmpty((await child.PostItAsync($"things/{thing}/papers", new { kind = "PAPER_KIND_RECEIPT", content = House.Pdf }, 400)).Wrong("kind"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Nobody_without_a_sign_in_gets_anything(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        var paper = await adult.PaperAsync(await adult.ThingAsync());
        using var nobody = foyer.NewBrowser();
        foreach (var path in (string[])["things", "jobs", "work", "people", "papers", $"papers/{paper}/file"]) await nobody.GetItAsync(path, 401);
        (await nobody.GetAsync($"/tablinum/papers/{paper}/file", Ct)).Is(HttpStatusCode.Redirect);
        // The pages' sign-in is for pages.
        using var alex = await foyer.SignInAsync("alex");
        await alex.GetItAsync("things", 401);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_uploaded_file_is_kept_and_never_a_page(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var thing = await adult.ThingAsync();
        foreach (var bad in (string[])["<!doctype html><script>alert(1)</script>", "<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'/>", "GIF89a", "PK\u0003\u0004"])
        {
            Assert.StartsWith("Choose a PDF", (await adult.PostItAsync($"things/{thing}/papers", new { name = "manual.pdf", content = Encoding.UTF8.GetBytes(bad) }, 400)).Wrong("content"));
        }

        Assert.NotEmpty((await adult.PostItAsync($"things/{thing}/papers", new { name = "Nothing" }, 400)).Wrong("content"));
        await adult.PostItAsync($"things/{Guid.NewGuid()}/papers", new { content = House.Pdf }, 404);

        // As big as it may be, and one byte more.
        var big = new byte[10 * 1024 * 1024];
        House.Pdf.CopyTo(big, 0);
        var largest = await adult.PaperAsync(thing, content: big, name: "Largest");
        Assert.Equal(big.Length, (await adult.GetByteArrayAsync($"/tablinum/v1/papers/{largest}/file", Ct)).Length);
        Assert.Contains("10 MB", (await adult.PostItAsync($"things/{thing}/papers", new { content = (byte[])[.. big, 0] }, 400)).Wrong("content"));

        // A PDF that's also a page, named as one: a download, whatever it says inside.
        byte[] sly = [.. "%PDF-1.4 <html><script>alert(document.cookie)</script>"u8];
        Assert.NotEmpty((await adult.PostItAsync($"things/{thing}/papers", new { content = sly, name = "x\r\nSet-Cookie: a=b" }, 400)).Wrong("name"));
        var file = await adult.PaperAsync(thing, content: sly, name: "x\".html; filename=y.html");
        var photo = await adult.PaperAsync(thing, "PHOTO", House.Png, "Behind it");
        foreach (var (who, root) in new[] { (adult, "/tablinum/v1/papers/"), (alex, "/tablinum/papers/") })
        {
            using var pdf = await who.GetAsync($"{root}{file}/file", Ct);
            pdf.Is(HttpStatusCode.OK);
            Assert.Equal(sly, await pdf.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal(("application/pdf", "attachment"), (pdf.Content.Headers.ContentType!.MediaType, pdf.Content.Headers.ContentDisposition!.DispositionType));
            Assert.EndsWith(".pdf", pdf.Content.Headers.ContentDisposition.FileName!.Trim('"'));
            using var png = await who.GetAsync($"{root}{photo}/file", Ct);
            Assert.Equal(("image/png", "inline"), (png.Content.Headers.ContentType!.MediaType, png.Content.Headers.ContentDisposition!.DispositionType));
            foreach (var answer in new[] { pdf, png })
            {
                Assert.Equal("nosniff", Assert.Single(answer.Headers.GetValues("X-Content-Type-Options")));
                var policy = Assert.Single(answer.Headers.GetValues("Content-Security-Policy"));
                Assert.Contains("default-src 'none'", policy);
                Assert.Contains("sandbox", policy);
                Assert.True(answer.Headers.CacheControl is { Private: true } or { NoStore: true } or { NoCache: true }, $"{root}: {answer.Headers.CacheControl}");
            }
        }

        // Pages keep their own.
        Assert.DoesNotContain("sandbox", Assert.Single((await alex.GetAsync("/tablinum/things", Ct)).Headers.GetValues("Content-Security-Policy")));

        // Gone with its thing.
        await adult.DeleteItAsync($"things/{thing}");
        await adult.GetItAsync($"papers/{file}/file", 404);
    }

    [Fact]
    public async Task What_makes_no_sense_is_refused_by_field()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var wrong = await adult.PostItAsync("things", new { name = " ", kind = 99, boughtOn = "yesterday", notes = new string('x', 2001) }, 400);
        Assert.All(["name", "kind", "boughtOn", "notes"], f => Assert.NotEmpty(wrong.Wrong(f)));
        var thing = await adult.ThingAsync();
        await adult.PostItAsync("things", new { name = "x\0" }, 400);
        wrong = await adult.PostItAsync("jobs", new { thingId = thing, name = "x", personId = Guid.NewGuid(), minutes = -1, uses = new[] { new { consumableId = Guid.NewGuid(), amount = 0 } } }, 400);
        Assert.All(["schedule", "personId", "minutes", "uses"], f => Assert.True(wrong.Wrong(f).Length > 0, f + ": " + wrong));
        Assert.NotEmpty((await adult.PostItAsync("jobs", new { thingId = Guid.NewGuid(), name = "x", schedule = new { yearly = new { month = 2, day = 29 } } }, 400)).Wrong("thingId"));
        Assert.NotEmpty((await adult.PostItAsync("jobs", new { thingId = thing, name = "x", schedule = new { yearly = new { month = 2, day = 30 } } }, 400)).Wrong("schedule"));
        Assert.NotEmpty((await adult.PostItAsync("jobs", new { thingId = thing, name = "x", schedule = new { every = new { count = 0, unit = "UNIT_WEEKS" } } }, 400)).Wrong("schedule"));
        await adult.GetItAsync("things/not-an-id", 404);
        await adult.DeleteItAsync($"jobs/{Guid.NewGuid()}", 404);
        await adult.PostItAsync("consumables", new { name = "Filter", size = "20 cm" });
        Assert.NotEmpty((await adult.PostItAsync("consumables", new { name = "filter", size = "20 CM" }, 400)).Wrong("name"));
    }

    [Fact]
    public async Task Jobs_between_two_days()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        var thing = await adult.ThingAsync();
        await adult.JobAsync(thing, "Before", 1);
        await adult.JobAsync(thing, "First", 2);
        await adult.JobAsync(thing, "Last", 9);
        await adult.JobAsync(thing, "After", 10);
        Assert.Equal(["First", "Last"], (await adult.GetItAsync($"jobs?dueFrom={House.In(2)}&dueTo={House.In(9)}")).All("jobs").Select(j => j.Say("name")));
    }

    [Fact]
    public async Task Whoever_goes_leaves_what_they_did()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        await adult.MeAsync();
        var gran = await adult.PostAsJsonAsync("/v1/people", new { name = "Gran", role = "HOUSEHOLD_ROLE_ADULT" }, Ct);
        Assert.True(gran.IsSuccessStatusCode, await gran.Content.ReadAsStringAsync(Ct));
        var id = (await adult.GetItAsync("people")).All("people").Single(p => p.Say("name") == "Gran").Id();
        var thing = await adult.ThingAsync();
        var job = await adult.JobAsync(thing, person: id);
        Assert.Equal("Gran", job.Say("personName"));
        await adult.PostItAsync($"jobs/{job.Id()}:finish", new { round = job.Say("round"), personId = id });
        Assert.NotEmpty((await adult.PostItAsync($"jobs/{job.Id()}:finish", new { }, 400)).Wrong("round"));
        await using var db = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var gone = db.CreateCommand("DELETE FROM home.people WHERE name = 'Gran'")) Assert.Equal(1, await gone.ExecuteNonQueryAsync(Ct));
        Assert.Equal("", (await adult.GetItAsync($"jobs/{job.Id()}")).Say("personId"));
        Assert.Equal("Gran", (await adult.GetItAsync("work")).All("work").Single().Say("personName"));
    }

    [Fact]
    public void Pages_have_only_the_api() => Assert.Empty(ApiOnly.Offenders(typeof(TablinumModule).Assembly));
}
