using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Potager.IntegrationTests;

/// <summary>What Mise goes on saying is ready after a spray, when it's slow, loses an answer or doesn't answer at all.</summary>
public sealed partial class SprayDiaryTests
{
    /// <summary>Mise's pantry, as far as the garden's link goes.</summary>
    private sealed class Pantry : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public ConcurrentDictionary<string, JsonNode> Items { get; } = new();
        public ConcurrentQueue<string> Asked { get; } = new();
        /// <summary>Before anything is done, and after it's done but not answered.</summary>
        public TimeSpan Slow { get; set; }
        public TimeSpan Late { get; set; }
        public bool Down { get; set; }
        public string Url => _app.Urls.First();

        private Pantry()
        {
            var builder = WebApplication.CreateBuilder();
            HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
            _app = builder.Build();
            _app.Run(AnswerAsync);
        }

        public static async Task<Pantry> StartAsync()
        {
            var pantry = new Pantry();
            await pantry._app.StartAsync(Ct);
            return pantry;
        }

        public bool Ready(string name) => Items.Values.Any(i => (string)i["name"]! == name && (bool)i["inSeason"]!);

        private async Task AnswerAsync(HttpContext c)
        {
            Asked.Enqueue(c.Request.Method);
            if (Down) { c.Response.StatusCode = 503; return; }
            await Task.Delay(Slow, c.RequestAborted);
            c.Response.ContentType = "application/json";
            JsonNode? said = null;
            if (c.Request.Method != "GET")
            {
                said = (await JsonNode.ParseAsync(c.Request.Body))!;
                var id = c.Request.Method == "PUT" ? c.Request.Path.Value!.Split('/')[^1] : Guid.NewGuid().ToString();
                (said["id"], said["key"]) = (id, Links.MisePantry.Key((string)said["name"]!));
                Items[id] = said;
                await Task.Delay(Late, c.RequestAborted);
            }

            await c.Response.WriteAsync(said?.ToJsonString() ?? new JsonObject { ["items"] = new JsonArray([.. Items.Values.Select(i => i.DeepClone())]) }.ToJsonString(), c.RequestAborted);
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private async Task<(Pantry Mise, Arrangement Foyer, HttpClient Api)> WithPantryAsync()
    {
        var mise = await Pantry.StartAsync();
        var foyer = await Garden.StartAsync(services, split: false, null, $"--Self:FrontUrl={mise.Url}/");
        return (mise, foyer, await foyer.ApiAsync("parent"));
    }

    [Fact]
    public async Task Mise_is_told_even_when_its_answer_to_the_harvest_was_lost()
    {
        var (mise, foyer, api) = await WithPantryAsync();
        await using var _1 = mise;
        await using var _2 = foyer;
        using var _3 = api;
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, -2);
        mise.Late = TimeSpan.FromSeconds(3);
        Assert.Equal("PANTRY_NOT_ANSWERING", (string)(await PickAsync(api, planting, pantry: true))["pantry"]!);
        Assert.True(mise.Ready("Tomatoes"));

        // Not answering, the spray says it may still be listed.
        (mise.Late, mise.Down) = (TimeSpan.Zero, true);
        var product = await ProductAsync(api);
        var spray = await SprayAsync(api, product, [bed]);
        Assert.Equal("Mise may still list tomatoes as ready in the garden.", (string)spray["pantryNote"]!);

        // Answering again, the next one takes it off, and nothing's left to say.
        mise.Down = false;
        spray = await SprayAsync(api, product, [bed]);
        Assert.Equal((false, ""), (mise.Ready("Tomatoes"), (string?)spray["pantryNote"] ?? ""));

        // What was put there is still known as ours: the next harvest's note takes its place.
        foreach (var s in (await api.ReadAsync(Sprays)).All("sprays")) (await api.DeleteAsync($"{Sprays}/{(string)s!["id"]!}", Ct)).EnsureSuccessStatusCode();
        await api.AddAsync(Harvests, new { harvest = new { plantingId = planting, amount = 750, unit = "HARVEST_UNIT_GRAM" }, putInPantry = true });
        Assert.EndsWith("750 g", (string)Assert.Single(mise.Items.Values)["note"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Put_right_or_recorded_after_a_spray_mise_is_told_too()
    {
        var (mise, foyer, api) = await WithPantryAsync();
        await using var _1 = mise;
        await using var _2 = foyer;
        using var _3 = api;
        var (sprayed, other) = (await api.BedAsync("Sprayed"), await api.BedAsync("Other"));
        await SprayAsync(api, await ProductAsync(api, days: 20), [sprayed], 2);
        var tomatoes = await api.PlantingAsync("Tomatoes", other, 60, -2);
        await PickAsync(api, tomatoes, pantry: true);
        await api.AddAsync(Harvests, new { harvest = new { plantId = await api.PlantAsync("Basil"), amount = 5, unit = "HARVEST_UNIT_GRAM" }, putInPantry = true });
        Assert.True(mise.Ready("Tomatoes") && mise.Ready("Basil"));

        // It was in the sprayed one all along.
        var its = (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == tomatoes)!;
        (its["bedId"], its["alwaysThere"]) = (sprayed, true);
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + tomatoes, its, Ct)).EnsureSuccessStatusCode();
        Assert.StartsWith("No picking until", await SaysAsync(api, tomatoes), StringComparison.Ordinal);
        Assert.False(mise.Ready("Tomatoes"));
        Assert.True(mise.Ready("Basil"));

        // Only written down now, and in when it was sprayed.
        await api.PlantingAsync("Basil", sprayed, 30, -2);
        Assert.False(mise.Ready("Basil"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Many_plants_and_a_slow_mise_dont_hold_a_spray_up(bool silent)
    {
        var (mise, foyer, api) = await WithPantryAsync();
        await using var _1 = mise;
        await using var _2 = foyer;
        using var _3 = api;
        var bed = await api.BedAsync();
        string[] plants = ["Tomatoes", "Basil", "Lettuce", "Carrots", "Beans"];
        foreach (var plant in plants) await PickAsync(api, await api.PlantingAsync(plant, bed, 60, -2), pantry: true);
        Assert.All(plants, p => Assert.True(mise.Ready(p)));
        var product = await ProductAsync(api);
        mise.Asked.Clear();
        // Silent, it's asked once and no more. Slow, one after another would be nine seconds.
        mise.Slow = silent ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(900);
        var took = Stopwatch.StartNew();
        var spray = await SprayAsync(api, product, [bed]);
        Assert.InRange(took.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(6));
        Assert.Single(mise.Asked, "GET");
        if (silent) Assert.Single(mise.Asked);
        Assert.StartsWith("Mise may still list ", (string)spray["pantryNote"]!, StringComparison.Ordinal);
        Assert.Contains("No picking until", await SaysAsync(api, (string)(await api.ReadAsync("/potager/v1/plantings")).All("plantings")[0]!["id"]!), StringComparison.Ordinal);

        // What it didn't get to, the next one does.
        mise.Slow = TimeSpan.Zero;
        spray = await SprayAsync(api, product, [bed]);
        Assert.All(plants, p => Assert.False(mise.Ready(p)));
        Assert.Equal("", (string?)spray["pantryNote"] ?? "");
    }

    [Fact]
    public async Task A_bare_trees_fruit_may_still_be_listed()
    {
        var (mise, foyer, api) = await WithPantryAsync();
        await using var _1 = mise;
        await using var _2 = foyer;
        using var _3 = api;
        var tree = await api.BedAsync(also: new { name = "Lemon tree", kind = "BED_KIND_TREE" });
        await api.AddAsync("/potager/v1/plants", new { name = "Lemons" });
        await api.AddAsync(Harvests, new { harvest = new { plantId = await api.PlantAsync("Lemons"), treeId = tree, amount = 5, unit = "HARVEST_UNIT_GRAM" }, putInPantry = true });
        var product = await ProductAsync(api);
        mise.Down = true;
        Assert.Equal("Mise may still list lemons as ready in the garden.", (string)(await SprayAsync(api, product, [tree]))["pantryNote"]!);
        mise.Down = false;
        Assert.Equal("", (string?)(await SprayAsync(api, product, [tree]))["pantryNote"] ?? "");
        Assert.False(mise.Ready("Lemons"));
    }

    [Fact]
    public async Task What_wasnt_sprayed_keeps_waiting_for_mise()
    {
        var (mise, foyer, api) = await WithPantryAsync();
        await using var _1 = mise;
        await using var _2 = foyer;
        using var _3 = api;
        var (sprayed, other) = (await api.BedAsync("Sprayed"), await api.BedAsync("Other"));
        await PickAsync(api, await api.PlantingAsync("Tomatoes", sprayed, 60, -2), pantry: true);
        mise.Down = true;
        var waits = (string)(await api.AddAsync(Harvests, new { harvest = new { plantingId = await api.PlantingAsync("Tomatoes", other, 60, -2), amount = 750, unit = "HARVEST_UNIT_GRAM" }, putInPantry = true }))["harvest"]!["id"]!;
        mise.Down = false;
        await SprayAsync(api, await ProductAsync(api), [sprayed]);
        Assert.False(mise.Ready("Tomatoes"));
        Assert.Equal(waits, (string)Assert.Single((await api.ReadAsync(Harvests)).All("harvests"), h => (bool?)h!["pantryWaiting"] == true)!["id"]!);

        // Put there, it's what's listed, and another spray of the first says nothing of it.
        Assert.Equal("PANTRY_READY", (string)(await api.AddAsync($"{Harvests}/{waits}:putInPantry", new { }))["pantry"]!);
        var again = await SprayAsync(api, (string)(await api.ReadAsync(Products)).All("products").Single()!["id"]!, [sprayed]);
        Assert.Equal((true, ""), (mise.Ready("Tomatoes"), (string?)again["pantryNote"] ?? ""));
    }
}
