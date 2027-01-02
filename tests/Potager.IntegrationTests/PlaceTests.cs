using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Foyer.Tests;

namespace Potager.IntegrationTests;

/// <summary>Whereabouts in a bed things are. The beds are invented.</summary>
public sealed partial class PlaceTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static object Part(int x, int y, int wide, int @long) => new { xCm = x, yCm = y, widthCm = wide, lengthCm = @long };
    private static Task<string> BoxAsync(HttpClient api, string name = "Box 1") => api.BedAsync(also: new { name, kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120 });
    private static async Task<JsonNode> PlantAsync(HttpClient api, string bed, string plant, object? area = null, int count = 0) =>
        await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync(plant), bedId = bed, patch = area, count });
    [GeneratedRegex("<form.*?</form>", RegexOptions.Singleline)] private static partial Regex Forms();
    [GeneratedRegex("<input[^>]*>|<select[^>]*>.*?</select>|<textarea[^>]*>[^<]*", RegexOptions.Singleline)] private static partial Regex Boxes();
    [GeneratedRegex(" name=\"([^\"]*)\"")] private static partial Regex Name();
    [GeneratedRegex(" value=\"([^\"]*)\"")] private static partial Regex Value();
    [GeneratedRegex("<option[^>]* selected[^>]*>")] private static partial Regex Chosen();

    /// <summary>What a browser would send if nothing were touched.</summary>
    private static Dictionary<string, string> Fields(string page, string handler)
    {
        var fields = new Dictionary<string, string>();
        foreach (var box in Boxes().Matches(Forms().Matches(page).Select(m => m.Value).Single(f => f.Contains($"value=\"{handler}\"", StringComparison.Ordinal))).Select(m => m.Value))
        {
            if (Name().Match(box) is not { Success: true } name || (box.Contains("type=\"radio\"", StringComparison.Ordinal) && !box.Contains(" checked", StringComparison.Ordinal))) continue;
            var holds = box.StartsWith("<textarea", StringComparison.Ordinal) ? box[(box.IndexOf('>') + 1)..] : Value().Match(box.StartsWith("<select", StringComparison.Ordinal) ? Chosen().Match(box).Value : box).Groups[1].Value;
            fields[name.Groups[1].Value] = WebUtility.HtmlDecode(holds);
        }

        return fields;
    }

    private static string Words(JsonNode? area) => area is null ? "" : $"{area["xCm"]} {area["yCm"]} {area["widthCm"]} {area["lengthCm"]}";

    [Fact]
    public async Task Two_plantings_share_a_bed_side_by_side()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        var basil = await PlantAsync(api, bed, "Basil", Part(0, 0, 100, 120), 9);
        var beans = await PlantAsync(api, bed, "Beans", Part(100, 0, 140, 120));
        Assert.Equal(("left end", 9, 0), ((string)basil["where"]!, (int)basil["count"]!, basil.All("warnings").Count));
        Assert.Empty(beans.All("warnings"));
        var one = await api.ReadAsync("/potager/v1/beds/" + bed);
        Assert.Equal(["0 0 100 120", "100 0 140 120"], one["bed"]!.All("growing").Select(g => Words(g!["patch"])).Order(StringComparer.Ordinal));
        Assert.Empty(one.All("free"));

        // Only inside the bed, only in one that's measured, and all of it or nothing.
        async Task RefusedAsync(string where, object patch) => Assert.Equal(["patch"], await (await api.PostAsJsonAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Basil"), bedId = where, patch }, Ct)).RefusedAsync());
        await RefusedAsync(bed, Part(200, 0, 50, 50));
        await RefusedAsync(bed, Part(-10, 0, 50, 50));
        await RefusedAsync(bed, Part(0, 0, 0, 50));
        await RefusedAsync(bed, Part(int.MaxValue, 0, 50, 50));
        await RefusedAsync(await api.BedAsync("Not measured"), Part(0, 0, 50, 50));

        // Moved to another bed, where it was isn't where it is.
        var other = await BoxAsync(api, "Box 2");
        basil["bedId"] = other;
        using var moved = await api.PutAsJsonAsync("/potager/v1/plantings/" + basil["id"], basil, Ct);
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync(Ct));
        Assert.Null((await moved.Content.ReadFromJsonAsync<JsonNode>(Ct))!["patch"]);
    }

    [Fact]
    public async Task More_than_a_planting_can_say_is_left_unsaid()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync(also: new { name = "Paddock", widthCm = 5000, lengthCm = 5000 });
        var carrots = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Carrots"), bedId = bed, patch = Part(0, 0, 5000, 5000), spacingCm = 5 });
        Assert.Equal(0, (int)carrots["count"]!);
        carrots["note"] = "Too many";
        using var saved = await api.PutAsJsonAsync("/potager/v1/plantings/" + (string)carrots["id"]!, carrots, Ct);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Planted_offline_where_the_bed_no_longer_reaches_its_kept_without_its_place()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        using var alex = await foyer.SignInAsync("alex");
        var form = Fields(await alex.GetStringAsync("/potager/plantings/new?bed=" + bed, Ct), "planting");
        (form["Form.Plant"], form["Form.X"], form["Form.Y"], form["Form.Wide"], form["Form.Long"], form["Form.Note"]) = (await api.PlantAsync("Basil"), "1.40", "0", "1", "1.2", "By the tap");
        // Measured again before the phone is back.
        var now = (await api.ReadAsync("/potager/v1/beds/" + bed))["bed"]!;
        now["widthCm"] = 120;
        (await api.PutAsJsonAsync("/potager/v1/beds/" + bed, now, Ct)).EnsureSuccessStatusCode();
        async Task<string> SendAsync(bool later)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Post, "/potager/plantings/new") { Content = new FormUrlEncodedContent(form) };
            if (later) ask.Headers.Add("X-Foyer-Change", Guid.NewGuid().ToString());
            using var answer = await alex.SendAsync(ask, Ct);
            return answer.StatusCode == HttpStatusCode.Redirect ? new Uri(foyer.Address, answer.Headers.Location!).AbsolutePath : await answer.Content.ReadAsStringAsync(Ct);
        }

        // At once, there's someone to ask.
        Assert.Contains("Keep it inside the bed.", await SendAsync(later: false), StringComparison.Ordinal);
        Assert.Equal("/potager/garden", await SendAsync(later: true));
        // Its answer was lost: it's the same one.
        Assert.Equal("/potager/garden", await SendAsync(later: true));
        var kept = Assert.Single((await api.ReadAsync("/potager/v1/plantings?growing=true")).All("plantings"))!;
        Assert.Null(kept["patch"]);
        Assert.Equal("By the tap\nWhereabouts in the bed is left out: it didn't fit any more.", (string)kept["note"]!);
    }

    [Fact]
    public async Task Planted_in_a_bed_that_has_gone_the_form_comes_back_and_says_so()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        await BoxAsync(api, "Box 2");
        using var alex = await foyer.SignInAsync("alex");
        var form = Fields(await alex.GetStringAsync("/potager/plantings/new?bed=" + bed, Ct), "planting");
        (form["Form.Plant"], form["Form.X"], form["Form.Y"], form["Form.Wide"], form["Form.Long"]) = (await api.PlantAsync("Basil"), "0", "0", "1", "1");
        (await api.DeleteAsync("/potager/v1/beds/" + bed, Ct)).EnsureSuccessStatusCode();
        using var answer = await alex.PostAsync(new Uri("/potager/plantings/new", UriKind.Relative), new FormUrlEncodedContent(form), Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("id=\"bed-error\">It", await answer.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty((await api.ReadAsync("/potager/v1/plantings")).All("plantings"));
    }

    [Fact]
    public async Task An_overlap_is_said_and_allowed()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        var basil = await PlantAsync(api, bed, "Basil", Part(0, 0, 100, 120));
        var beans = await PlantAsync(api, bed, "Beans", Part(90, 0, 100, 120));
        Assert.Equal(["This overlaps the basil."], beans.All("warnings").Select(w => (string)w!));
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("This overlaps the basil.", await alex.GetStringAsync("/potager/plantings/" + beans["id"], Ct), StringComparison.Ordinal);
        // Over with, it's in nothing's way.
        await api.AddAsync($"/potager/v1/plantings/{basil["id"]}:finish", new { outcome = "OUTCOME_WELL" });
        Assert.All((await api.ReadAsync("/potager/v1/plantings"))["plantings"]!.AsArray(), p => Assert.Empty(p!.All("warnings")));
    }

    [Fact]
    public async Task A_bed_with_room_is_still_free_for_what_fits()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        await PlantAsync(api, bed, "Basil", Part(80, 0, 80, 120));
        var guide = await api.ReadAsync("/potager/v1/planting-guide");
        Assert.Empty(guide.All("freeBeds"));
        Assert.Equal([("left end", "0 0 80 120"), ("right end", "160 0 80 120")], guide.All("free").Select(f => ((string)f!["where"]!, Words(f["patch"]))));

        // Asked about one spot, that comes first, with how many go there.
        guide = await api.ReadAsync($"/potager/v1/planting-guide?bed_id={bed}&x_cm=200&y_cm=50");
        Assert.Equal("160 0 80 120", Words(guide.All("free")[0]!["patch"]));
        Assert.All(guide.All("plants").Where(p => (int?)p!["plant"]!["spacingFromCm"] > 0), p =>
        {
            var apart = (int)p!["plant"]!["spacingFromCm"]!;
            Assert.Equal(Math.Max(1, 80 / apart) * Math.Max(1, 120 / apart), (int)p["fits"]!);
        });

        using var alex = await foyer.SignInAsync("alex");
        var form = await alex.GetStringAsync($"/potager/plantings/new?bed={bed}&x=200&y=50", Ct);
        Assert.Matches($"value=\"{bed}:160:0:80:120\" selected", form);
        Assert.Contains($"/potager/plantings/new?bed={bed}&amp;x=40&amp;y=60", await alex.GetStringAsync("/potager/plants", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_beds_page_has_everything_that_grew_there()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        var elsewhere = await BoxAsync(api, "Box 2");
        foreach (var (plant, ago) in new[] { ("Beans", 200), ("Broccoli", 100) })
            await api.AddAsync($"/potager/v1/plantings/{await api.PlantingAsync(plant, bed, ago, 10)}:finish", new { outcome = "OUTCOME_SO_SO", finishedOn = Garden.Day(10 - ago) });
        await api.PlantingAsync("Basil", bed, 5, 30);
        await api.PlantingAsync("Garlic", elsewhere, 5, 30);

        var one = await api.ReadAsync("/potager/v1/beds/" + bed);
        Assert.Equal(["Broccoli", "Beans"], one.All("before").Select(p => (string)p!["plantName"]!));
        Assert.Equal(3, (await api.ReadAsync("/potager/v1/plantings?bed_id=" + bed)).All("plantings").Count);
        // A child may look, and is offered nothing to change.
        using var robin = await foyer.SignInAsync("child-robin");
        var page = await robin.GetStringAsync("/potager/beds/" + bed, Ct);
        foreach (var shown in (string[])["Basil", "Broccoli", "Beans", "So-so"]) Assert.Contains(shown, page, StringComparison.Ordinal);
        Assert.DoesNotContain("Garlic", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/plantings/new", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/edit", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_packets_spacing_decides_how_many()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        var packet = (string)(await api.AddAsync("/potager/v1/seed-packets:add", new { packets = new[] { new { plantName = "Basil", spacingCm = 40, rowSpacingCm = 60 } } })).All("packets")[0]!["id"]!;
        async Task<(int Count, int Apart)> SowAsync(object planting) => await api.AddAsync("/potager/v1/plantings", planting) is var p ? ((int?)p["count"] ?? 0, (int?)p["spacingCm"] ?? 0) : default;
        Assert.Equal((18, 40), await SowAsync(new { packetId = packet, bedId = bed, patch = Part(0, 0, 240, 120) }));
        Assert.Equal((12, 40), await SowAsync(new { packetId = packet, bedId = bed, patch = Part(0, 0, 240, 120), layout = "LAYOUT_ROWS" }));
        // What someone says is right, and with no place there's nothing to work it out from.
        Assert.Equal((5, 30), await SowAsync(new { packetId = packet, bedId = bed, patch = Part(0, 0, 240, 120), count = 5, spacingCm = 30 }));
        Assert.Equal((0, 0), await SowAsync(new { packetId = packet, bedId = bed }));
        // All of a round pot is one place.
        var pot = await api.BedAsync(also: new { name = "Pot", kind = "BED_KIND_POT", widthCm = 80 });
        Assert.Equal((3, 40), await SowAsync(new { packetId = packet, bedId = pot }));
    }

    [Fact]
    public async Task Its_place_is_chosen_kept_and_changed_on_plain_forms()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await BoxAsync(api);
        using var alex = await foyer.SignInAsync("alex");
        async Task<JsonNode> OnlyAsync() => Assert.Single((await api.ReadAsync("/potager/v1/plantings")).All("plantings"))!;
        async Task SendAsync(string page, string form, params (string Name, string Value)[] typed)
        {
            var fields = Fields(await alex.GetStringAsync(page, Ct), form);
            foreach (var (name, value) in typed) fields[name] = value;
            using var answer = await alex.PostAsync(page, new FormUrlEncodedContent(fields), Ct);
            Assert.True((int)answer.StatusCode is 302 or 303, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync(Ct)}");
        }

        await SendAsync("/potager/plantings/new", "planting", ("Form.Plant", await api.PlantAsync("Basil")), ("Form.Bed", bed + ":all"), ("Form.Count", "7"));
        Assert.Equal(("0 0 240 120", 7), (Words((await OnlyAsync())["patch"]), (int)(await OnlyAsync())["count"]!));
        // Saved again as it's shown, nothing changes. Typed numbers win over the list.
        var page = "/potager/plantings/" + (await OnlyAsync())["id"];
        await SendAsync(page, "planting");
        Assert.Equal(("0 0 240 120", 7), (Words((await OnlyAsync())["patch"]), (int)(await OnlyAsync())["count"]!));
        await SendAsync(page, "planting", ("Form.X", "1.2"), ("Form.Y", "0"), ("Form.Wide", "0.6"), ("Form.Long", "1.2"));
        Assert.Equal("120 0 60 120", Words((await OnlyAsync())["patch"]));
        await SendAsync(page, "planting", ("Form.Bed", bed));
        Assert.Null((await OnlyAsync())["patch"]);
    }
}
