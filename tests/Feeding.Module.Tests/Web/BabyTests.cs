using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Services.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public class BabyTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    /// <summary>By the home's own day, which may be the next one already.</summary>
    private static string Born(int daysAgo, string zone = "UTC") => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, zone).AddDays(-daysAgo).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Details_are_checked_kept_and_shared_with_todays_app()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // Nothing is made up before anything is said.
        var blank = await api.GetAsync<Baby>("baby");
        Assert.Equal(new Baby { Id = 1, ClientId = blank.ClientId, PutAway = false, SortOrder = 0, Colour = "blue" }, blank);
        Assert.Equal(["birth_date", "birth_length_cm", "birth_weight_kg", "name", "notes"],
            (await api.RefusedAsync(HttpMethod.Put, "baby", new Baby { Name = new('a', 61), BirthDate = "2010-01-01", BirthWeightKg = 3400, BirthLengthCm = 5, Notes = new('a', 2001) })).Keys.Order());
        Assert.Equal(["birth_date"], (await api.RefusedAsync(HttpMethod.Put, "baby", new Baby { BirthDate = Born(-3) })).Keys);
        Assert.Equal(["birth_date"], (await api.RefusedAsync(HttpMethod.Put, "baby", new Baby { BirthDate = "03/04/2026" })).Keys);

        var saved = await api.PutAsync<Baby>("baby", new Baby { Name = " Wren ", BirthDate = Born(100), Sex = BabySex.Female, BirthWeightKg = 3.42, BirthLengthCm = 50.5, Notes = "Eczema" });
        Assert.Equal(("Wren", Born(100), BabySex.Female, 3.42, 50.5, "Eczema"), (saved.Name, saved.BirthDate, saved.Sex, saved.BirthWeightKg, saved.BirthLengthCm, saved.Notes));
        Assert.Equal(saved, await api.GetAsync<Baby>("baby"));
        using var scope = app.Services.CreateScope();
        var theirs = scope.ServiceProvider.GetRequiredService<BabyProfileService>();
        var kept = await theirs.GetAsync();
        Assert.Equal(("Wren", "W", 3420m, "female"), (kept.Name, kept.Initial, kept.BirthWeightGrams, kept.Sex));
        Assert.Equal(Born(100), (await api.GetAsync<FormulaGuide>("formula-guide")).BirthDate);

        // Changed there meanwhile: said, not lost.
        kept.Notes = "Eczema, and egg";
        await theirs.SaveAsync(kept);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, "baby", saved));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, "baby", new Baby { Name = "Wren" }));
        Assert.Equal("Eczema, and egg", (await api.GetAsync<Baby>("baby")).Notes);
    }

    [Fact]
    public async Task Two_first_saves_at_once_keep_one_and_tell_the_other()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var both = await Task.WhenAll(Enumerable.Range(0, 6).Select(n => api.StatusAsync(HttpMethod.Put, "baby", new Baby { Name = $"Name {n}" })));
        Assert.Equal(1, both.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(5, both.Count(s => s == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task The_page_says_the_age_and_changes_the_details()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        Assert.Contains("href=\"/feeding/baby\"", await browser.PageAsync("/feeding/more"));
        var page = await browser.PageAsync("/feeding/baby");
        Assert.Contains("There's no date of birth yet", Browsing.Words(page));

        using var wrong = await browser.SubmitAsync(page, "baby", ("name", "Wren"), ("birth_date", Born(-9)), ("birth_weight_g", "lots"));
        var said = Browsing.Words(await wrong.Content.ReadAsStringAsync(Ct));
        Assert.Contains("Enter a number of g.", said);

        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6.1, Time = Rest.Ago(48) });
        using var saved = await browser.SubmitAsync(page, "baby", ("name", "Wren"), ("birth_date", Born(45, "Australia/Sydney")), ("sex", "1"), ("birth_weight_g", "3400 g"), ("notes", "Eczema"));
        Assert.Equal("/feeding/baby?done=saved", saved.Headers.Location!.PathAndQuery);
        var words = Browsing.Words(await browser.PageAsync("/feeding/baby?done=saved"));
        Assert.Contains("Wren", words);
        Assert.Contains("6 weeks, 3 days old", words);
        Assert.Contains("6.1 kg", words);
        Assert.Contains("2.7 kg since birth", words);
        Assert.Equal(3.4, (await api.GetAsync<Baby>("baby")).BirthWeightKg);
        var details = await browser.PageAsync("/feeding/baby");
        Assert.Equal("3400", Browsing.Form(details, "baby").Fields["birth_weight_g"]);
        using (var heavy = await browser.SubmitAsync(details, "baby", ("birth_weight_g", "9000"))) Assert.Contains("Use 300 to 8000 g.", Browsing.Words(await heavy.Content.ReadAsStringAsync(Ct)));
        // A page opened while it was asked in kg still says kg.
        var before = Browsing.Form(details, "baby");
        var fields = before.Fields.Where(f => f.Key != "birth_weight_g").Append(new("birth_weight_kg", "3.45"));
        using (var old = await browser.PostAsync(before.Action, new FormUrlEncodedContent(fields), Ct)) Assert.Equal(HttpStatusCode.Redirect, old.StatusCode);
        Assert.Equal(3.45, (await api.GetAsync<Baby>("baby")).BirthWeightKg);

        // Someone else's change to another thing meanwhile is put with this one, and shown before it's saved.
        var mine = await browser.PageAsync("/feeding/baby");
        var now = await api.GetAsync<Baby>("baby");
        now.Notes = "Eczema, and egg";
        await api.PutAsync<Baby>("baby", now);
        using var clash = await browser.SubmitAsync(mine, "baby", ("name", "Wren Rose"));
        var shown = await clash.Content.ReadAsStringAsync(Ct);
        Assert.Contains("This changed while you had it open", shown);
        using (await browser.SubmitAsync(shown, "baby")) { }
        var after = await api.GetAsync<Baby>("baby");
        Assert.Equal(("Wren Rose", "Eczema, and egg", 3.45), (after.Name, after.Notes, after.BirthWeightKg));

        // So is a weight from a page that asked for kilograms, with what it was opened with.
        var kept = Browsing.Form(await browser.PageAsync("/feeding/baby"), "baby").Fields;
        now = await api.GetAsync<Baby>("baby");
        now.Notes = "Eczema only";
        await api.PutAsync<Baby>("baby", now);
        var opened = System.Text.Json.Nodes.JsonNode.Parse(kept["opened"])!.AsObject();
        opened.Remove("birth_weight_g");
        opened["birth_weight_kg"] = "3.45";
        using var older = await browser.PostAsync("/feeding/baby", new FormUrlEncodedContent(kept.Where(f => f.Key is not ("birth_weight_g" or "opened"))
            .Append(new("birth_weight_kg", "3.52")).Append(new("opened", opened.ToJsonString()))), Ct);
        shown = await older.Content.ReadAsStringAsync(Ct);
        Assert.Contains("This changed while you had it open", shown);
        Assert.Equal("3520", Browsing.Form(shown, "baby").Fields["birth_weight_g"]);
        using (await browser.SubmitAsync(shown, "baby")) { }
        after = await api.GetAsync<Baby>("baby");
        Assert.Equal(("Eczema only", 3.52), (after.Notes, after.BirthWeightKg));

        // Who may only look reads them, and has no form.
        await AccessTests.LeaveAsync(app, browser, "feeding.log");
        var look = await browser.PageAsync("/feeding/baby");
        Assert.Contains("Eczema only", look);
        Assert.DoesNotContain("name=\"birth_date\"", look);
        using var refused = await browser.SubmitAsync(mine, "baby", ("name", "No"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
