using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>Two people at once, a page left open, a button pressed twice.</summary>
public partial class TogetherTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private Task<Arrangement> StartAsync() => Garden.StartAsync(services, split: false, ["potager"]);

    private static async Task<JsonNode> OnlyAsync(HttpClient api) => Assert.Single((await api.ReadAsync("/potager/v1/plantings")).All("plantings"))!;

    /// <summary>A page's form with everything already in it, as a browser would send it.</summary>
    private static async Task<Dictionary<string, string>> FormAsync(HttpClient browser, string path, string handler)
    {
        var page = await browser.GetStringAsync(path, Ct);
        var form = Forms().Matches(page).Select(m => m.Value).Single(f => f.Contains($"value=\"{handler}\"", StringComparison.Ordinal));
        // A box that isn't ticked isn't sent.
        return Inputs().Matches(form).Where(i => !i.Value.Contains("type=\"checkbox\"", StringComparison.Ordinal) || i.Value.Contains(" checked", StringComparison.Ordinal)).Select(i => (Name: Name().Match(i.Value).Groups[1].Value, Value: WebUtility.HtmlDecode(Value().Match(i.Value).Groups[1].Value)))
            .Where(i => i.Name.Length > 0).GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First().Value);
    }

    private static async Task<(HttpStatusCode Status, string Page)> SendAsync(HttpClient browser, string path, Dictionary<string, string> form)
    {
        using var answer = await browser.PostAsync(path, new FormUrlEncodedContent(form), Ct);
        return (answer.StatusCode, WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)));
    }

    /// <summary>Holds a change open, so what's asked meanwhile has read the old row and must wait for the new one.</summary>
    private static async Task<HttpStatusCode> MeanwhileAsync(Arrangement foyer, Func<PotagerDbContext, Task> change, Func<Task<HttpResponseMessage>> ask)
    {
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PotagerDbContext>();
        await using var held = await db.Database.BeginTransactionAsync(Ct);
        await change(db);
        var asked = ask();
        await Task.Delay(700, Ct);
        await held.CommitAsync(Ct);
        using var answer = await asked;
        return answer.StatusCode;
    }

    [Fact]
    public async Task An_old_page_doesnt_undo_a_finish()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var id = await api.PlantingAsync("Beans", await api.BedAsync(), 30, 30);
        var path = "/potager/plantings/" + id;
        var form = await FormAsync(alex, path, "planting");
        await api.AddAsync($"/potager/v1/plantings/{id}:finish", new { outcome = "OUTCOME_WELL", note = "Great" });

        form["Form.Bed"] = (string)(await OnlyAsync(api))["bedId"]!;
        form["Form.Note"] = "north end";
        var (status, page) = await SendAsync(alex, path, form);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Someone changed this while you had it open", page);
        Assert.Contains(">north end</textarea>", page);
        var kept = await OnlyAsync(api);
        Assert.Equal((Garden.Day(0), "OUTCOME_WELL", "Great"), ((string)kept["finishedOn"]!, (string)kept["outcome"]!, (string)kept["note"]!));

        // Having seen that, saving again is meant. It's still finished: the page now says so.
        var again = Inputs().Matches(Forms().Matches(page).Select(m => m.Value).Single(f => f.Contains("value=\"planting\"", StringComparison.Ordinal))).Select(m => m.Value).ToList();
        foreach (var box in again.Where(b => Name().IsMatch(b))) form[Name().Match(box).Groups[1].Value] = Value().Match(box).Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(alex, path, form)).Status);
        kept = await OnlyAsync(api);
        Assert.Equal((Garden.Day(0), "OUTCOME_WELL", "north end"), ((string)kept["finishedOn"]!, (string)kept["outcome"]!, (string)kept["note"]!));

        // The same for whoever uses the API: what they read is refused once it's old.
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync("/potager/v1/plantings/" + id, With(kept, "revision", "1"), Ct)).RefusedAsync());
    }

    [Fact]
    public async Task An_old_page_keeps_only_what_was_changed_on_it()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        await api.BedAsync("Aaa");
        var (moved, gone) = (await api.BedAsync("Bbb"), await api.BedAsync("Ccc"));
        var id = await api.PlantingAsync("Beans", gone, 30, 30);
        var path = "/potager/plantings/" + id;
        var form = await FormAsync(alex, path, "planting");
        (form["Form.Bed"], form["Form.Note"], form["Form.Ready"]) = (gone, "", Garden.Day(40));

        // Meanwhile it's moved, its bed goes, and someone writes a note over two lines.
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + id, new { plantId = await api.PlantAsync("Beans"), bedId = moved, startedOn = Garden.Day(-31), readyOn = Garden.Day(30), note = "North end\nMulched" }, Ct)).EnsureSuccessStatusCode();
        (await api.DeleteAsync("/potager/v1/beds/" + gone, Ct)).EnsureSuccessStatusCode();
        var (status, page) = await SendAsync(alex, path, form);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Matches($"<option value=\"{moved}\" selected", page);
        Assert.Contains(">North end\nMulched</textarea>", page);
        Assert.Contains($"name=\"Form.Started\" value=\"{Garden.Day(-31)}\"", page);
        Assert.Contains($"name=\"Form.Ready\" value=\"{Garden.Day(40)}\"", page);

        // Saved again as a browser would, with its line endings.
        foreach (var box in Inputs().Matches(Forms().Matches(page).Select(m => m.Value).Single(f => f.Contains("value=\"planting\"", StringComparison.Ordinal))).Select(m => m.Value).Where(b => Name().IsMatch(b))) form[Name().Match(box).Groups[1].Value] = Value().Match(box).Groups[1].Value;
        (form["Form.Bed"], form["Form.Note"]) = (moved, "North end\r\nMulched");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(alex, path, form)).Status);
        var kept = await OnlyAsync(api);
        Assert.Equal((moved, "North end\nMulched", Garden.Day(-31), Garden.Day(40)), ((string)kept["bedId"]!, (string)kept["note"]!, (string)kept["startedOn"]!, (string)kept["readyOn"]!));

        // A bed that goes while it's being chosen isn't quietly the first in the list.
        form = await FormAsync(alex, path, "planting");
        var chosen = await api.BedAsync("Ddd");
        (await api.DeleteAsync("/potager/v1/beds/" + chosen, Ct)).EnsureSuccessStatusCode();
        (form["Form.Bed"], form["Form.Note"]) = (chosen, "North end\r\nMulched");
        (_, page) = await SendAsync(alex, path, form);
        Assert.Contains("It's been removed. Choose another.", page);
        Assert.Matches($"<option value=\"{moved}\" selected", page);
    }

    [Fact]
    public async Task Finish_on_an_old_page_shows_that_its_finished()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var id = await api.PlantingAsync("Beans", await api.BedAsync(), 30, 30);
        var path = "/potager/plantings/" + id;
        var form = await FormAsync(alex, path, "finish");
        await api.AddAsync($"/potager/v1/plantings/{id}:finish", new { outcome = "OUTCOME_WELL", note = "Great" });
        (form["Finish.Outcome"], form["Finish.Note"]) = ("Failed", "Possums got in");
        var (status, page) = await SendAsync(alex, path, form);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("It's already finished", page);
        Assert.Contains("<strong>Went well</strong>", page);
        Assert.Contains(">Great\nPossums got in</textarea>", page);
        Assert.DoesNotContain("Finished with it?", page);
        // Nothing is changed until they say so.
        var kept = await OnlyAsync(api);
        Assert.Equal(("OUTCOME_WELL", "Great"), ((string)kept["outcome"]!, (string)kept["note"]!));

        form["Finish.Note"] = "";
        Assert.Contains(">Great</textarea>", (await SendAsync(alex, path, form)).Page);
    }

    [Fact]
    public async Task Too_much_is_told_the_limit()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        foreach (var (amount, says) in new[] { (100_000.001, "No more than 100,000"), (0, "more than nothing"), (0.0001, "more than nothing"), (-1, "more than nothing") })
        {
            using var answer = await api.PostAsJsonAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync("Beans"), amount, unit = "HARVEST_UNIT_GRAM" } }, Ct);
            Assert.Contains(says, await answer.Content.ReadAsStringAsync(Ct));
        }

        await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync("Beans"), amount = 100_000, unit = "HARVEST_UNIT_GRAM" } });
    }

    private static JsonNode With(JsonNode node, string name, string value)
    {
        node[name] = value;
        return node;
    }

    [Fact]
    public async Task Finishing_twice_is_once()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var id = await api.PlantingAsync("Beans", await api.BedAsync(), 30, 30);
        await api.AddAsync($"/potager/v1/plantings/{id}:finish", new { outcome = "OUTCOME_WELL", note = "Bolted" });
        var second = await api.AddAsync($"/potager/v1/plantings/{id}:finish", new { outcome = "OUTCOME_FAILED", note = "Bolted", finishedOn = Garden.Day(-1) });
        Assert.Equal((Garden.Day(0), "OUTCOME_WELL", "Bolted"), ((string)second["finishedOn"]!, (string)second["outcome"]!, (string)second["note"]!));

        var other = await api.PlantingAsync("Basil", (string)(await api.ReadAsync("/potager/v1/beds"))["beds"]![0]!["id"]!, 30, 30);
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => api.AddAsync($"/potager/v1/plantings/{other}:finish", new { outcome = "OUTCOME_WELL", note = "Once" })));
        Assert.All(both, p => Assert.Equal("Once", (string)p["note"]!));
    }

    [Fact]
    public async Task What_grows_always_has_a_bed()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var (bed, beans) = (await api.BedAsync(), await api.PlantAsync("Beans"));
        var id = await api.PlantingAsync("Beans", bed, 30, 30);
        Assert.Equal(["bed_id"], await (await api.PutAsJsonAsync("/potager/v1/plantings/" + id, new { plantId = beans, startedOn = Garden.Day(-30) }, Ct)).RefusedAsync());

        // Planted while its bed is being removed.
        var second = Guid.Parse(await api.BedAsync("Second"));
        Assert.Equal(HttpStatusCode.BadRequest, await MeanwhileAsync(foyer, async db =>
        {
            db.Plantings.Add(new() { Id = Guid.CreateVersion7(), PlantId = Guid.Parse(beans), BedId = second, StartedOn = Garden.Today, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }, () => api.DeleteAsync("/potager/v1/beds/" + second, Ct)));
        Assert.All((await api.ReadAsync("/potager/v1/plantings?growing=true")).All("plantings"), p => Assert.NotEqual("", (string)p!["bedId"]!));

        // Said to be growing again while its bed is being removed: nothing in the planting's own row stops that.
        await api.AddAsync($"/potager/v1/plantings/{id}:finish", new { outcome = "OUTCOME_WELL" });
        var bedId = Guid.Parse(bed);
        Assert.Equal(HttpStatusCode.BadRequest, await MeanwhileAsync(foyer, async db =>
        {
            await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {bedId} FOR UPDATE").SingleAsync(Ct);
            await db.Beds.Where(b => b.Id == bedId).ExecuteDeleteAsync(Ct);
        }, () => api.PutAsJsonAsync("/potager/v1/plantings/" + id, new { plantId = beans, bedId = bed, startedOn = Garden.Day(-30) }, Ct)));
    }

    [Fact]
    public async Task A_spray_removed_as_something_is_found_to_have_had_it_holds_nothing_back()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var (bed, beans) = (await api.BedAsync(), await api.PlantAsync("Beans"));
        var planting = await api.PlantingAsync("Beans", bed, 2, 30);
        var product = (string)(await api.AddAsync("/potager/v1/spray-products", new { name = "Copper", withholdingDays = 30 }))["id"]!;
        await api.AddAsync("/potager/v1/sprays", new { spray = new { productId = product, bedIds = new[] { bed }, sprayedAt = DateTimeOffset.UtcNow.AddDays(-5).ToString("O", System.Globalization.CultureInfo.InvariantCulture) } });

        // It went in before the spray after all.
        Assert.Equal(HttpStatusCode.OK, await MeanwhileAsync(foyer, db => db.Sprays.ExecuteDeleteAsync(Ct), () => api.PutAsJsonAsync("/potager/v1/plantings/" + planting, new { plantId = beans, bedId = bed, startedOn = Garden.Day(-10) }, Ct)));
        Assert.Equal("", (string?)(await OnlyAsync(api))["noPicking"] ?? "");
    }

    [Fact]
    public async Task Changing_what_someone_else_just_removed_is_not_found()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var beans = await api.PlantAsync("Beans");
        var planting = await api.PlantingAsync("Beans", bed, 30, 30);
        var mint = await api.PlantAsync("Mint");
        var harvest = (string)(await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = beans, amount = 1, unit = "HARVEST_UNIT_EACH" } }))["harvest"]!["id"]!;

        var (p, m, h) = (Guid.Parse(planting), Guid.Parse(mint), Guid.Parse(harvest));
        Assert.Equal(HttpStatusCode.NotFound, await MeanwhileAsync(foyer, db => db.Plantings.Where(x => x.Id == p).ExecuteDeleteAsync(Ct), () => api.PutAsJsonAsync("/potager/v1/plantings/" + planting, new { plantId = beans, bedId = bed, startedOn = Garden.Day(-30) }, Ct)));
        Assert.Equal(HttpStatusCode.NotFound, await MeanwhileAsync(foyer, db => db.Plants.Where(x => x.Id == m).ExecuteDeleteAsync(Ct), () => api.PutAsJsonAsync("/potager/v1/plants/" + mint, new { name = "Mint" }, Ct)));
        Assert.Equal(HttpStatusCode.NotFound, await MeanwhileAsync(foyer, db => db.Beds.ExecuteDeleteAsync(Ct), () => api.PutAsJsonAsync("/potager/v1/beds/" + bed, new { name = "Back fence" }, Ct)));
        Assert.Equal(HttpStatusCode.NotFound, await MeanwhileAsync(foyer, db => db.Harvests.Where(x => x.Id == h).ExecuteDeleteAsync(Ct), () => api.DeleteAsync("/potager/v1/harvests/" + harvest, Ct)));

        var gone = await api.PlantingAsync("Beans", await api.BedAsync("Second"), 30, 30);
        var g = Guid.Parse(gone);
        Assert.Equal(HttpStatusCode.NotFound, await MeanwhileAsync(foyer, db => db.Plantings.Where(x => x.Id == g).ExecuteDeleteAsync(Ct), () => api.PostAsJsonAsync($"/potager/v1/plantings/{gone}:finish", new { outcome = "OUTCOME_WELL" }, Ct)));
    }

    [Fact]
    public async Task The_same_harvest_sent_twice_is_one()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var form = await FormAsync(alex, "/potager/harvests/new", "harvest");
        (form["Form.What"], form["Form.Amount"], form["Form.Unit"]) = ("plant:" + await api.PlantAsync("Basil"), "1,500", "Gram");
        var both = await Task.WhenAll(SendAsync(alex, "/potager/harvests/new", form), SendAsync(alex, "/potager/harvests/new", form));
        Assert.All(both, b => Assert.Equal(HttpStatusCode.Redirect, b.Status));
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(alex, "/potager/harvests/new", form)).Status);
        Assert.Equal(1500, (double)Assert.Single((await api.ReadAsync("/potager/v1/harvests")).All("harvests"))!["amount"]!);

        // Back, and something else in the same form: it isn't lost, and it isn't guessed at.
        form["Form.Amount"] = "7";
        var (status, page) = await SendAsync(alex, "/potager/harvests/new", form);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("That one's already saved", page);
        form["Form.Id"] = Id().Match(page).Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(alex, "/potager/harvests/new", form)).Status);
        Assert.Equal(2, (await api.ReadAsync("/potager/v1/harvests")).All("harvests").Count);
    }

    [Fact]
    public async Task The_same_planting_sent_twice_is_one()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var bed = await api.BedAsync();
        var form = await FormAsync(alex, "/potager/plantings/new", "planting");
        (form["Form.Plant"], form["Form.Bed"]) = (await api.PlantAsync("Basil"), bed);
        var both = await Task.WhenAll(SendAsync(alex, "/potager/plantings/new", form), SendAsync(alex, "/potager/plantings/new", form));
        Assert.All(both, b => Assert.Equal(HttpStatusCode.Redirect, b.Status));
        await OnlyAsync(api);

        form["Form.Note"] = "Another lot";
        var (status, page) = await SendAsync(alex, "/potager/plantings/new", form);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("That one's already saved", page);
        form["Form.Id"] = Id().Match(page).Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(alex, "/potager/plantings/new", form)).Status);
        Assert.Equal(2, (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Count);
        Assert.Equal(["id"], await (await api.PostAsJsonAsync("/potager/v1/plantings", new { id = "mine", plantId = form["Form.Plant"], bedId = bed }, Ct)).RefusedAsync());
    }

    /// <summary>Foyer's queue takes any page for a success, so why not is in the address.</summary>
    [Fact]
    public async Task What_a_phone_sends_later_is_done_or_says_why_not()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var bed = await api.BedAsync();
        var id = await api.PlantingAsync("Beans", bed, 30, 30);
        async Task<string> LaterAsync(string path, Dictionary<string, string> form)
        {
            using var answer = await alex.SendAsync(new(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
            Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
            return Uri.UnescapeDataString(answer.Headers.Location!.ToString());
        }

        var harvest = await FormAsync(alex, "/potager/harvests/new", "harvest");
        (harvest["Form.What"], harvest["Form.Amount"], harvest["Form.Unit"]) = ("planting:" + id, "none", "Gram");
        Assert.EndsWith("/potager/harvests/new?error=Say how much: more than nothing.", await LaterAsync("/potager/harvests/new", harvest));
        harvest["Form.Amount"] = "5";
        Assert.DoesNotContain("error=", await LaterAsync("/potager/harvests/new", harvest));

        var planting = await FormAsync(alex, "/potager/plantings/new", "planting");
        Assert.Contains("error=Choose a plant.", await LaterAsync("/potager/plantings/new", planting));

        var finish = await FormAsync(alex, "/potager/plantings/" + id, "finish");
        var to = $"/potager/plantings/{id}?finish=1";
        finish["Finish.Outcome"] = "Unspecified";
        Assert.Contains("error=Say how it went.", await LaterAsync(to, finish));
        finish["Finish.Outcome"] = "Well";
        Assert.DoesNotContain("error=", await LaterAsync(to, finish));
        // Its answer was lost, so it comes again; and somebody else's said otherwise.
        Assert.DoesNotContain("error=", await LaterAsync(to, finish));
        (finish["Finish.Outcome"], finish["Finish.Note"]) = ("Failed", "Possums got in");
        Assert.EndsWith("error=Someone else had finished it. You wrote: Possums got in", await LaterAsync(to, finish));
        Assert.Equal("OUTCOME_WELL", (string)(await OnlyAsync(api))["outcome"]!);
    }

    [Fact]
    public async Task A_job_ticked_offline_belongs_to_the_day_it_was_pressed()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var bed = await api.BedAsync(also: new { name = "Big pot", waterEveryDays = 1 });
        await api.PlantingAsync("Beans", bed, 30, 30);
        var form = await FormAsync(alex, "/potager/jobs", "water-" + bed);
        async Task TickAsync(string what, DateTimeOffset pressed, bool later)
        {
            form["at"] = pressed.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            using var ask = new HttpRequestMessage(HttpMethod.Post, "/potager/jobs/" + what) { Content = new FormUrlEncodedContent(form) };
            if (later) ask.Headers.Add("X-Foyer-Change", Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Redirect, (await alex.SendAsync(ask, Ct)).StatusCode);
        }

        async Task<int> DueAsync() => (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Count;
        // Yesterday's watering isn't today's.
        await TickAsync("done", DateTimeOffset.UtcNow.AddDays(-1), later: true);
        Assert.Equal(1, await DueAsync());
        Assert.Contains("yesterday", (string)(await api.ReadAsync("/potager/v1/jobs"))["jobs"]![0]!["detail"]!);
        // Sent at once, the phone's clock isn't asked; and one that's ahead means now.
        await TickAsync("done", DateTimeOffset.UtcNow.AddDays(-5), later: false);
        Assert.Equal(0, await DueAsync());
        using (var undo = await api.PostAsJsonAsync($"/potager/v1/jobs/water-{bed}:undo", new { }, Ct)) undo.EnsureSuccessStatusCode();
        Assert.Equal(1, await DueAsync());
        await TickAsync("done", DateTimeOffset.UtcNow.AddDays(3), later: true);
        Assert.Equal(0, await DueAsync());
        Assert.Equal(["done_on"], await (await api.PostAsJsonAsync($"/potager/v1/jobs/water-{bed}:done", new { doneOn = Garden.Day(1) }, Ct)).RefusedAsync());
    }

    /// <summary>A page left open or kept since yesterday undoes yesterday's tick, whenever it's pressed or sent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_takes_back_the_tick_it_was_beside(bool later)
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var bed = await api.BedAsync(also: new { name = "Big pot", waterEveryDays = 1 });
        await api.PlantingAsync("Beans", bed, 30, 30);
        await api.AddAsync($"/potager/v1/jobs/water-{bed}:done", new { });
        var form = await FormAsync(alex, "/potager/jobs", "water-" + bed);
        Assert.Equal(Garden.Day(0), form["on"]);
        // The page is a day old: its tick was yesterday's, and somebody has ticked today's since.
        await api.AddAsync($"/potager/v1/jobs/water-{bed}:done", new { doneOn = Garden.Day(-1) });
        (form["on"], form["at"]) = (Garden.Day(-1), DateTimeOffset.UtcNow.AddSeconds(-5).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        using var ask = new HttpRequestMessage(HttpMethod.Post, "/potager/jobs/undo") { Content = new FormUrlEncodedContent(form) };
        if (later) ask.Headers.Add("X-Foyer-Change", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Redirect, (await alex.SendAsync(ask, Ct)).StatusCode);
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var left = Assert.Single(await scope.ServiceProvider.GetRequiredService<PotagerDbContext>().JobTicks.ToListAsync(Ct));
        Assert.Equal(Garden.Day(0), left.DoneOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Any_day_in_the_address_shows_a_season()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        foreach (var on in (string[])["1999-01-01", "2000-01-01", "2199-12-31", "2300-01-01", "0001-01-01", "9999-12-31", "junk", ""])
        {
            using var answer = await alex.GetAsync("/potager/harvests?on=" + on, Ct);
            Assert.Equal((on, HttpStatusCode.OK), (on, answer.StatusCode));
        }
    }

    [GeneratedRegex("<form.*?</form>", RegexOptions.Singleline)]
    private static partial Regex Forms();
    [GeneratedRegex("<input[^>]*>")]
    private static partial Regex Inputs();
    [GeneratedRegex(" name=\"([^\"]+)\"")]
    private static partial Regex Name();
    [GeneratedRegex(" value=\"([^\"]*)\"")]
    private static partial Regex Value();
    [GeneratedRegex("name=\"Form.Id\" value=\"([^\"]+)\"")]
    private static partial Regex Id();
}
