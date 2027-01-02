using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Potager.Data;

[assembly: AssemblyFixture(typeof(Services))]

namespace Potager.IntegrationTests;

/// <summary>Foyer with the real garden and the real kitchen, whole or a container each, over real ports.</summary>
internal static class Garden
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    public static Task<Arrangement> StartAsync(Services services, bool split, string[]? parts = null, params string[] extra) =>
        Arrangement.StartAsync(services, split, parts ?? ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], Arrangement.NoRounds, extra);

    /// <summary>A database with Foyer's own tables in it and a home, and none of the garden's yet.</summary>
    public static async Task<string> WithAHomeAsync(this Services services)
    {
        var database = await services.NewDatabaseAsync();
        await using var home = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options);
        await home.Database.MigrateAsync(Ct);
        return database;
    }

    /// <summary>The garden's tables by themselves, for a test that brings them up to date a step at a time.</summary>
    public static PotagerDbContext TablesOn(string database) =>
        new(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options);

    public static Task<Guid> HomeThereAsync(this PotagerDbContext db) => db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM home.households").SingleAsync(Ct);

    /// <summary>Says where home is and waits for its weather, with no rain.</summary>
    public static async Task DryAsync(this Arrangement foyer, HttpClient api)
    {
        foyer.Weather.Rain = 0;
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.ReadAsync("/potager/v1/garden"))["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
    }

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(10));
    public static string Day(int fromToday) => Today.AddDays(fromToday).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static async Task<JsonNode> ReadAsync(this HttpClient api, string path) => (await api.GetFromJsonAsync<JsonNode>(path, Ct))!;

    /// <summary>Posts, expecting it to work.</summary>
    public static async Task<JsonNode> AddAsync(this HttpClient api, string path, object body)
    {
        using var answer = await api.PostAsJsonAsync(path, body, Ct);
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, $"{path}: {(int)answer.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>What was wrong, by field.</summary>
    public static async Task<string[]> RefusedAsync(this HttpResponseMessage answer)
    {
        using (answer)
        {
            var text = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True((int)answer.StatusCode == 400, $"{(int)answer.StatusCode} {text}");
            return [.. JsonNode.Parse(text)!["details"]![0]!["fieldViolations"]!.AsArray().Select(v => (string)v!["field"]!)];
        }
    }

    public static async Task<string> BedAsync(this HttpClient api, string name = "Back fence", object? also = null) => (string)(await api.AddAsync("/potager/v1/beds", also ?? new { name }))["id"]!;

    public static async Task<string> AreaAsync(this HttpClient api, string name = "Garden", int width = 900, int length = 600, int north = 0) =>
        (string)(await api.AddAsync("/potager/v1/areas", new { name, widthCm = width, lengthCm = length, northDeg = north }))["id"]!;

    public static async Task<string> PlantAsync(this HttpClient api, string name) =>
        (string)(await api.ReadAsync("/potager/v1/plants"))["plants"]!.AsArray().First(p => (string)p!["name"]! == name)!["id"]!;

    public static async Task<string> PlantingAsync(this HttpClient api, string plant, string bed, int startedAgo, int readyIn) =>
        (string)(await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync(plant), bedId = bed, startedOn = Day(-startedAgo), readyOn = Day(readyIn) }))["id"]!;

    public static JsonArray All(this JsonNode answer, string name) => answer[name]?.AsArray() ?? [];
}
