using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;

namespace Potager.IntegrationTests;

/// <summary>The harvest is saved whatever Mise does; only the offer comes and goes.</summary>
public partial class PantryLinkTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private const string Offer = "Put it in Mise&#x27;s pantry too", Quiet = "Mise isn&#x27;t available just now";

    private static async Task<JsonNode> PickAsync(HttpClient api, string plant, bool pantry = true, double grams = 500) =>
        await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync(plant), amount = grams, unit = "HARVEST_UNIT_GRAM" }, putInPantry = pantry });

    private static async Task<JsonNode?> InGardenAsync(HttpClient api, string name) =>
        (await api.ReadAsync("/mise/v1/pantry-items")).All("items").SingleOrDefault(i => (string)i!["location"]! == "PANTRY_LOCATION_GARDEN" && string.Equals((string)i["name"]!, name, StringComparison.OrdinalIgnoreCase));

    private static async Task<string> PageAsync(HttpClient who, string path)
    {
        using var answer = await who.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return (await answer.Content.ReadAsStringAsync(Ct)).Replace("Mise's", "Mise&#x27;s").Replace("isn't", "isn&#x27;t");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_a_child_picks_goes_in_the_pantry_as_them(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var child = await foyer.ApiAsync("child");
        Assert.Contains(Offer, await PageAsync(await foyer.SignInAsync("child-robin"), "/potager/harvests/new"));
        var saved = await PickAsync(child, "Tomatoes");
        Assert.Equal(("PANTRY_READY", true), ((string)saved["pantry"]!, (bool)saved["harvest"]!["inPantry"]!));
        var item = (await InGardenAsync(child, "Tomatoes"))!;
        Assert.True((bool)item["inSeason"]!);
        Assert.Matches("^Picked .*: 500 g$", (string)item["note"]!);

        // Again is the same one, and a note of their own is theirs.
        await PickAsync(child, "Tomatoes", grams: 750);
        Assert.EndsWith("750 g", (string)(await InGardenAsync(child, "Tomatoes"))!["note"]!);
        (await child.PutAsJsonAsync("/mise/v1/pantry-items/" + (string)item["id"]!, new { name = "tomato", location = "PANTRY_LOCATION_GARDEN", note = "By the gate" }, Ct)).EnsureSuccessStatusCode();
        await PickAsync(child, "Tomatoes");
        var kept = (await InGardenAsync(child, "tomato"))!;
        Assert.Equal(("By the gate", true), ((string)kept["note"]!, (bool)kept["inSeason"]!));

        // Not asked for: Mise hears nothing, and it can be put there later.
        var quiet = await PickAsync(child, "Basil", pantry: false);
        Assert.Equal("PANTRY_UNSPECIFIED", (string)quiet["pantry"]!);
        Assert.Null(await InGardenAsync(child, "Basil"));
        var later = await child.AddAsync($"/potager/v1/harvests/{(string)quiet["harvest"]!["id"]!}:putInPantry", new { });
        Assert.Equal("PANTRY_READY", (string)later["pantry"]!);
        Assert.NotNull(await InGardenAsync(child, "Basil"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task With_mise_off_or_closed_to_them_there_is_no_sign_of_it(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var robin = await foyer.SignInAsync("child-robin");
        // Closed to these two children, and not to the adult.
        foreach (var p in (await api.ReadAsync("/v1/people")).All("people").Where(p => ((string)p!["role"]!).EndsWith("CHILD", StringComparison.Ordinal)))
        {
            (await api.PatchAsJsonAsync($"/v1/people/{(string)p!["id"]!}/access", new { changes = new Dictionary<string, bool> { ["mise"] = false } }, Ct)).EnsureSuccessStatusCode();
        }

        await Arrangement.SettleAsync();
        await NoneAsync(child, robin);
        Assert.Equal("PANTRY_READY", (string)(await PickAsync(api, "Carrots"))["pantry"]!);

        (await api.PutAsJsonAsync("/v1/parts/mise", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await NoneAsync(api, await foyer.SignInAsync("alex"));

        static async Task NoneAsync(HttpClient api, HttpClient browser)
        {
            var saved = await PickAsync(api, "Zucchini");
            Assert.NotNull(saved["harvest"]!["id"]);
            Assert.Equal("PANTRY_UNSPECIFIED", (string)saved["pantry"]!);
            Assert.False((bool)saved["harvest"]!["pantryWaiting"]!);
            Assert.Equal("PANTRY_UNSPECIFIED", (string)(await api.ReadAsync("/potager/v1/harvests"))["pantry"]!);
            foreach (var path in (string[])["/potager/harvests/new", "/potager/harvests", "/potager/harvests?pantry=waiting"])
            {
                var page = await PageAsync(browser, path);
                Assert.DoesNotContain("pantry", page[page.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Mise", page[page.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task With_mise_stopped_the_harvest_is_kept_and_can_be_tried_again()
    {
        await using var foyer = await Garden.StartAsync(services, split: true);
        using var api = await foyer.ApiAsync("parent");
        var alex = await foyer.SignInAsync("alex");
        await foyer.StopOneAsync("mise");

        // Stopped cleanly or not, the page answers in good time and says so.
        var token = Token().Match(await PageAsync(alex, "/potager/harvests/new")).Groups[1].Value;
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        using var posted = await alex.PostAsync("/potager/harvests/new", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["_handler"] = "harvest", ["Form.What"] = "plant:" + await api.PlantAsync("Beans"), ["Form.Amount"] = "1,5", ["Form.Unit"] = "Kilogram", ["Form.On"] = Garden.Day(0), ["Form.InPantry"] = "true",
        }), Ct);
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(6));
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.EndsWith("&pantry=waiting", posted.Headers.Location!.ToString());
        var page = await PageAsync(alex, posted.Headers.Location.ToString());
        Assert.Contains("The harvest is saved.", page);
        Assert.Contains("Beans, 1.5 kg", page);
        Assert.Contains("Try again", page);
        Assert.Contains(Quiet, page);

        await foyer.StartOneAsync("mise");
        await Arrangement.SettleAsync();
        page = await PageAsync(alex, "/potager/harvests");
        Assert.DoesNotContain(Quiet, page);
        var id = (string)(await api.ReadAsync("/potager/v1/harvests"))["harvests"]![0]!["id"]!;
        using var again = await alex.PostAsync("/potager/harvests/pantry", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value, ["id"] = id, ["on"] = Garden.Day(0) }), Ct);
        Assert.EndsWith("&pantry=in", again.Headers.Location!.ToString());
        Assert.NotNull(await InGardenAsync(api, "Beans"));
        Assert.DoesNotContain("Try again", await PageAsync(alex, "/potager/harvests"));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
