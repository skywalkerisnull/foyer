using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>The starting plants' figures, looked up again.</summary>
public sealed partial class FiguresTests(Services services)
{
    private const string Figures = "/potager/v1/plants:figures", Use = "/potager/v1/plants:useFigures";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")] private static partial Regex Token();
    [GeneratedRegex("name=\"_handler\" value=\"([^\"]+)\"")] private static partial Regex Handler();

    private static async Task<Dictionary<string, JsonNode>> PlantsAsync(HttpClient api) => (await api.ReadAsync("/potager/v1/plants")).All("plants").ToDictionary(p => (string)p!["name"]!, p => p!);
    private static int Of(JsonNode plant, string field) => (int?)plant[field] ?? 0;

    // Figures made up to stand for the ones a garden from before still has.
    private const string Before = """
        UPDATE potager.plants SET days_from = b.d1, days_to = b.d2, spacing_from_cm = b.s1, spacing_to_cm = b.s2, sow_from = b.m1, sow_to = b.m2, months_for = 2, old_days = true, old_spacing = true, source = 'Gardenate, sub-tropical Australia' FROM (VALUES
            ('beans', 60, 90, 10, 20, 8, 3), ('broccoli', 55, 125, 35, 50, 2, 3), ('capsicums', 65, 95, 25, 55, 8, 1), ('carrots', 95, 125, 10, 25, 2, 11), ('garlic', 60, NULL, 10, 15, 3, 6), ('mint', 60, 90, 30, NULL, 7, 11), ('tomatoes', 95, 125, 40, 60, 1, 12)) AS b (k, d1, d2, s1, s2, m1, m2) WHERE key = b.k;

        """;

    /// <summary>A garden from before, as <paramref name="sql"/> left it.</summary>
    private async Task<Arrangement> FromBeforeAsync(string sql)
    {
        var database = await services.NewDatabaseAsync();
        await using (var home = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options)) await home.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        await using (var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
            await db.Database.ExecuteSqlRawAsync(Before, Ct);
            await db.Database.ExecuteSqlRawAsync(sql, Ct);
        }

        return await Arrangement.StartOnAsync(database, services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], Arrangement.NoRounds);
    }

    [Fact]
    public async Task A_garden_nobody_has_begun_starts_with_the_new_ones()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var plants = await PlantsAsync(api);
        Assert.Equal((60, 90, 0, 0), (Of(plants["Beans"], "daysFrom"), Of(plants["Beans"], "daysTo"), Of(plants["Beans"], "spacingFromCm"), Of(plants["Beans"], "spacingToCm")));
        Assert.All(plants.Values, p => Assert.DoesNotContain("Gardenate", (string)p["source"]!, StringComparison.Ordinal));
        // How far apart is only given where its source lets anyone use it.
        Assert.Equal(["Radishes"], plants.Where(p => Of(p.Value, "spacingFromCm") > 0).Select(p => p.Key));
        Assert.Equal(["Basil", "Coriander", "Garlic", "Mint", "Parsley", "Snow peas", "Strawberries"], plants.Where(p => Of(p.Value, "daysFrom") == 0).Select(p => p.Key).Order());
        Assert.Equal(["Beans", "Beetroot", "Broccoli", "Carrots", "Coriander", "Garlic", "Mint", "Potatoes", "Snow peas", "Strawberries"], plants.Where(p => Of(p.Value, "sowFrom") == 0).Select(p => p.Key).Order());
        Assert.Equal((10, 12, "Its months are from a chart of October to December, so others may do too."), (Of(plants["Pumpkins"], "sowFrom"), Of(plants["Pumpkins"], "sowTo"), (string)plants["Pumpkins"]["note"]!));
        Assert.Equal("These figures are for climbing beans.", (string)plants["Beans"]["note"]!);
        Assert.StartsWith("We've found no months for it in the subtropics", (string)plants["Beans"]["monthsSays"]!, StringComparison.Ordinal);
        Assert.Equal("", (string?)plants["Tomatoes"]["monthsSays"] ?? "");
        Assert.Empty((await api.ReadAsync(Figures)).All("plants"));
        using var robin = await foyer.SignInAsync("robin");
        Assert.Contains("how long it takes to harvest", await robin.GetStringAsync("/potager/plants/" + (string)plants["Snow peas"]["id"]!, Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("how long it takes to harvest", await robin.GetStringAsync("/potager/plants/" + (string)plants["Tomatoes"]["id"]!, Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/plants/figures", await robin.GetStringAsync("/potager/plants", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_in_use_is_offered_them_and_nothing_changes_until_theyre_used()
    {
        // Someone has corrected the capsicums' days, and the beans have a season behind them.
        await using var foyer = await FromBeforeAsync("UPDATE potager.plants SET chosen = true WHERE key = 'beans'; UPDATE potager.plants SET days_from = 100, days_to = NULL, old_days = false WHERE key = 'capsicums'");
        using var api = await foyer.ApiAsync("parent");
        var plants = await PlantsAsync(api);
        Assert.Equal((60, 90, 10, 20, 8, 3), (Of(plants["Beans"], "daysFrom"), Of(plants["Beans"], "daysTo"), Of(plants["Beans"], "spacingFromCm"), Of(plants["Beans"], "spacingToCm"), Of(plants["Beans"], "sowFrom"), Of(plants["Beans"], "sowTo")));
        Assert.StartsWith("We couldn't check these months", (string)plants["Beans"]["monthsSays"]!, StringComparison.Ordinal);
        var offered = (await api.ReadAsync(Figures)).All("plants").ToDictionary(p => (string)p!["plant"]!["name"]!, p => p!);
        Assert.DoesNotContain("Radishes", offered.Keys);
        // Its days are the family's, and an empty distance is no better than the one it has.
        Assert.DoesNotContain("Capsicums", offered.Keys);
        Assert.All(offered.Values, f => Assert.False((bool?)f["spacing"] ?? false));
        Assert.Equal((true, 0), ((bool?)offered["Mint"]["days"] ?? false, Of(offered["Mint"], "newDaysFrom")));
        Assert.Equal(offered.Count, (int)(await api.ReadAsync("/potager/v1/planting-guide"))["figuresToChange"]!);

        using var child = await foyer.ApiAsync("child");
        string Id(string plant) => (string)plants[plant]["id"]!;
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync(Figures, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Use, new { plantIds = new[] { Id("Beans") } }, Ct)).StatusCode);
        Assert.Equal(["plant_ids"], await (await api.PostAsJsonAsync(Use, new { }, Ct)).RefusedAsync());

        // Changed since by the family, so it's theirs.
        plants["Carrots"]["spacingFromCm"] = 6;
        (await api.PutAsJsonAsync("/potager/v1/plants/" + Id("Carrots"), plants["Carrots"], Ct)).EnsureSuccessStatusCode();
        var used = (await api.AddAsync(Use, new { plantIds = new[] { Id("Beans"), Id("Broccoli"), Id("Capsicums"), Id("Carrots"), Id("Mint") } })).All("plants").ToDictionary(p => (string)p!["name"]!, p => p!);
        // The beans' days are what they were, so there was nothing to use.
        Assert.DoesNotContain("Beans", used.Keys);
        Assert.Equal((60, 90, 35, 50), (Of(used["Broccoli"], "daysFrom"), Of(used["Broccoli"], "daysTo"), Of(used["Broccoli"], "spacingFromCm"), Of(used["Broccoli"], "spacingToCm")));
        Assert.DoesNotContain("Capsicums", used.Keys);
        Assert.Equal((60, 6), (Of(used["Carrots"], "daysFrom"), Of(used["Carrots"], "spacingFromCm")));
        Assert.Equal((0, 30), (Of(used["Mint"], "daysFrom"), Of(used["Mint"], "spacingFromCm")));
        // Its months are still the ones it came with.
        Assert.Equal("Months: Gardenate, sub-tropical Australia. Other figures: Health and Wellbeing Queensland", (string)used["Broccoli"]["source"]!);
        Assert.Empty((await api.AddAsync(Use, new { plantIds = new[] { Id("Broccoli") } })).All("plants"));

        // The rest from the page, as a plain form.
        using var robin = await foyer.SignInAsync("robin");
        Assert.Contains("/potager/plants/figures", await robin.GetStringAsync("/potager/plants", Ct), StringComparison.Ordinal);
        var page = await robin.GetStringAsync("/potager/plants/figures", Ct);
        Assert.Contains("Ready in: left empty, as we found nothing to go by, instead of 60 days", page, StringComparison.Ordinal);
        Assert.Contains("creativecommons.org/licenses/by/4.0/", page, StringComparison.Ordinal);
        var fields = new Dictionary<string, string> { ["plant"] = Id("Tomatoes"), ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value), ["_handler"] = Handler().Match(page).Groups[1].Value };
        using var answer = await robin.PostAsync("/potager/plants/figures", new FormUrlEncodedContent(fields), Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal((60, 40), (Of((await PlantsAsync(api))["Tomatoes"], "daysFrom"), Of((await PlantsAsync(api))["Tomatoes"], "spacingFromCm")));
    }

    [Fact]
    public async Task A_form_opened_before_theyre_used_doesnt_put_the_old_ones_back()
    {
        await using var foyer = await FromBeforeAsync("UPDATE potager.plants SET chosen = true WHERE key = 'beans'; UPDATE potager.plants SET source = 'Gardenate, sub-tropical Australia; spacing from Nan' WHERE key = 'tomatoes'");
        using var api = await foyer.ApiAsync("parent");
        using var robin = await foyer.SignInAsync("robin");
        var plant = (await PlantsAsync(api))["Tomatoes"];
        var one = "/potager/plants/" + (string)plant["id"]!;
        var fields = Fields(await robin.GetStringAsync(one, Ct));
        (await api.AddAsync(Use, new { plantIds = new[] { (string)plant["id"]! } })).ToString();
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync("/potager/v1/plants/" + (string)plant["id"]!, plant, Ct)).RefusedAsync());

        // Shown again as it is now, with only what was typed over it.
        fields["Form.Note"] = "By the shed";
        using var answer = await robin.PostAsync(one, new FormUrlEncodedContent(fields), Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var again = await answer.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Someone changed this while you had it open", again, StringComparison.Ordinal);
        fields = Fields(again);
        Assert.Equal(("60", "40", "By the shed"), (fields["Form.Days"], fields["Form.Space"], fields["Form.Note"]));
        using var saved = await robin.PostAsync(one, new FormUrlEncodedContent(fields), Ct);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        plant = (await PlantsAsync(api))["Tomatoes"];
        Assert.Equal((60, 40, "By the shed"), (Of(plant, "daysFrom"), Of(plant, "spacingFromCm"), (string)plant["note"]!));
        Assert.EndsWith("; spacing from Nan", (string)plant["source"]!, StringComparison.Ordinal);
        // Without one, it's whatever's there, as before.
        plant["revision"] = "";
        (await api.PutAsJsonAsync("/potager/v1/plants/" + (string)plant["id"]!, plant, Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Whats_being_saved_as_theyre_used_isnt_written_over()
    {
        await using var foyer = await FromBeforeAsync("UPDATE potager.plants SET chosen = true WHERE key = 'beans'");
        using var api = await foyer.ApiAsync("parent");
        var id = (string)(await PlantsAsync(api))["Tomatoes"]["id"]!;
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PotagerDbContext>();
        await using var saving = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlAsync($"UPDATE potager.plants SET days_from = 75, days_to = NULL, old_days = false WHERE id = {Guid.Parse(id)}", Ct);
        var use = api.AddAsync(Use, new { plantIds = new[] { id } });
        // Until it's waiting for that.
        while (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE NOT granted AND pid IN (SELECT pid FROM pg_stat_activity WHERE datname = current_database())").SingleAsync(Ct) == 0 && !use.IsCompleted) await Task.Delay(20, Ct);
        await saving.CommitAsync(Ct);
        await use;
        var now = (await PlantsAsync(api))["Tomatoes"];
        Assert.Equal((75, 0, 40), (Of(now, "daysFrom"), Of(now, "daysTo"), Of(now, "spacingFromCm")));
    }

    /// <summary>The plant form as a browser without JavaScript would send it.</summary>
    private static Dictionary<string, string> Fields(string page)
    {
        var form = Form().Match(page).Value;
        var fields = Box().Matches(form).Where(m => !m.Value.Contains("type=\"checkbox\"", StringComparison.Ordinal) && !m.Value.Contains("type=\"radio\"", StringComparison.Ordinal) || m.Value.Contains(" checked", StringComparison.Ordinal))
            .ToDictionary(m => Named().Match(m.Value).Groups[1].Value, m => WebUtility.HtmlDecode(Valued().Match(m.Value).Groups[1].Value));
        foreach (Match s in Select().Matches(form)) fields[s.Groups[1].Value] = Chosen().Match(s.Value) is { Success: true } on ? on.Groups[1].Value : "0";
        return fields;
    }

    [GeneratedRegex("<form method=\"post\"(?! action).*?</form>", RegexOptions.Singleline)] private static partial Regex Form();
    [GeneratedRegex("<input[^>]*name=[^>]*>")] private static partial Regex Box();
    [GeneratedRegex("name=\"([^\"]*)\"")] private static partial Regex Named();
    [GeneratedRegex("value=\"([^\"]*)\"")] private static partial Regex Valued();
    [GeneratedRegex("<select[^>]*name=\"([^\"]*)\".*?</select>", RegexOptions.Singleline)] private static partial Regex Select();
    [GeneratedRegex("value=\"([^\"]*)\"[^>]*selected")] private static partial Regex Chosen();
}
