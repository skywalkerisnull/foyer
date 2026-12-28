using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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

    /// <summary>A garden from before, as <paramref name="sql"/> left it.</summary>
    private async Task<Arrangement> FromBeforeAsync(string sql)
    {
        var database = await services.NewDatabaseAsync();
        await using (var home = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options)) await home.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        await using (var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(m => m.EndsWith("_Advice", StringComparison.Ordinal)), Ct);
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
        Assert.Equal((60, 90, 15, 30), (Of(plants["Beans"], "daysFrom"), Of(plants["Beans"], "daysTo"), Of(plants["Beans"], "spacingFromCm"), Of(plants["Beans"], "spacingToCm")));
        Assert.All(plants.Values, p => Assert.DoesNotContain("Gardenate", (string)p["source"]!, StringComparison.Ordinal));
        Assert.Equal(["Basil", "Coriander", "Garlic", "Mint", "Snow peas", "Strawberries"], plants.Where(p => Of(p.Value, "daysFrom") == 0).Select(p => p.Key).Order());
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
        await using var foyer = await FromBeforeAsync("UPDATE potager.plants SET chosen = true WHERE key = 'beans'; UPDATE potager.plants SET days_from = 100, days_to = NULL WHERE key = 'capsicums'");
        using var api = await foyer.ApiAsync("parent");
        var plants = await PlantsAsync(api);
        Assert.Equal((60, 90, 10, 20, 8, 3), (Of(plants["Beans"], "daysFrom"), Of(plants["Beans"], "daysTo"), Of(plants["Beans"], "spacingFromCm"), Of(plants["Beans"], "spacingToCm"), Of(plants["Beans"], "sowFrom"), Of(plants["Beans"], "sowTo")));
        Assert.StartsWith("We couldn't check these months", (string)plants["Beans"]["monthsSays"]!, StringComparison.Ordinal);
        var offered = (await api.ReadAsync(Figures)).All("plants").ToDictionary(p => (string)p!["plant"]!["name"]!, p => p!);
        Assert.DoesNotContain("Radishes", offered.Keys);
        Assert.Equal((false, true), ((bool?)offered["Capsicums"]["days"] ?? false, (bool?)offered["Capsicums"]["spacing"] ?? false));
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
        var used = (await api.AddAsync(Use, new { plantIds = new[] { Id("Beans"), Id("Capsicums"), Id("Carrots"), Id("Mint") } })).All("plants").ToDictionary(p => (string)p!["name"]!, p => p!);
        Assert.Equal((60, 90, 15, 30, 8, 3), (Of(used["Beans"], "daysFrom"), Of(used["Beans"], "daysTo"), Of(used["Beans"], "spacingFromCm"), Of(used["Beans"], "spacingToCm"), Of(used["Beans"], "sowFrom"), Of(used["Beans"], "sowTo")));
        Assert.Equal((100, 0, 30, 38), (Of(used["Capsicums"], "daysFrom"), Of(used["Capsicums"], "daysTo"), Of(used["Capsicums"], "spacingFromCm"), Of(used["Capsicums"], "spacingToCm")));
        Assert.Equal((60, 6), (Of(used["Carrots"], "daysFrom"), Of(used["Carrots"], "spacingFromCm")));
        Assert.Equal((0, 45), (Of(used["Mint"], "daysFrom"), Of(used["Mint"], "spacingFromCm")));
        Assert.DoesNotContain("Gardenate", (string)used["Beans"]["source"]!, StringComparison.Ordinal);
        Assert.Empty((await api.AddAsync(Use, new { plantIds = new[] { Id("Beans") } })).All("plants"));

        // The rest from the page, as a plain form.
        using var robin = await foyer.SignInAsync("robin");
        Assert.Contains("/potager/plants/figures", await robin.GetStringAsync("/potager/plants", Ct), StringComparison.Ordinal);
        var page = await robin.GetStringAsync("/potager/plants/figures", Ct);
        Assert.Contains("Ready in: left empty, as we found nothing to go by, instead of 60 days", page, StringComparison.Ordinal);
        var fields = new Dictionary<string, string> { ["plant"] = Id("Tomatoes"), ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value), ["_handler"] = Handler().Match(page).Groups[1].Value };
        using var answer = await robin.PostAsync("/potager/plants/figures", new FormUrlEncodedContent(fields), Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal((60, 45), (Of((await PlantsAsync(api))["Tomatoes"], "daysFrom"), Of((await PlantsAsync(api))["Tomatoes"], "spacingFromCm")));
    }
}
