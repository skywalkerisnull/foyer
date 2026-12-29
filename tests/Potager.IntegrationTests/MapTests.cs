using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Npgsql;

namespace Potager.IntegrationTests;

/// <summary>The garden's map (docs/adr/0016): each change by itself, kept whoever else is changing something, and undone by whoever made it.</summary>
public partial class MapTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private async Task<(Arrangement Foyer, HttpClient Api)> StartAsync(bool sized = true)
    {
        var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        var api = await foyer.ApiAsync("parent");
        await api.ReadAsync("/v1/assistants");
        if (sized) await api.AreaAsync(north: 90);
        return (foyer, api);
    }

    private static async Task<JsonNode> PutAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PutAsJsonAsync("/potager/v1/" + path, body, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, said);
        return JsonNode.Parse(said)!;
    }

    private static Task<HttpResponseMessage> TryPlaceAsync(HttpClient api, string bed, object body) => api.PostAsJsonAsync($"/potager/v1/beds/{bed}:place", body, Ct);
    private static async Task<JsonNode> PlaceAsync(HttpClient api, string bed, int x, int y, int turn = 0, string revision = "", int width = 200, int length = 100) =>
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { widthCm = width, lengthCm = length, placement = new { xCm = x, yCm = y, turnDeg = turn }, revision });

    private static async Task<JsonNode> BedAsync(HttpClient api, string id) => (await api.ReadAsync("/potager/v1/garden")).All("beds").First(b => (string)b!["id"]! == id)!;
    private static async Task<JsonNode> AreaAsync(HttpClient api) => (await api.ReadAsync("/potager/v1/garden")).All("areas")[0]!;
    private static (int X, int Y, int Turn, int Width, int Length)? Where(JsonNode bed) => bed["placement"] is { } at ? ((int)at["xCm"]!, (int)at["yCm"]!, (int)at["turnDeg"]!, (int)bed["widthCm"]!, (int)bed["lengthCm"]!) : null;
    private static async Task<string?> LastAsync(HttpClient api) => (string?)(await api.ReadAsync("/potager/v1/garden"))["lastMove"]?["id"];
    private static Task<JsonNode> UndoAsync(HttpClient api, string move) => api.AddAsync($"/potager/v1/garden/moves/{move}:undo", new { });

    [Fact]
    public async Task A_bed_from_before_the_map_is_listed_and_blocks_nothing()
    {
        var (foyer, api) = await StartAsync(sized: false);
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync(also: new { name = "Back bed", size = "2.4 by 1.2 m" });
        await api.PlantingAsync("Tomatoes", bed, 30, 30);
        Assert.Empty((await api.ReadAsync("/potager/v1/garden")).All("areas"));
        Assert.Null(Where(await BedAsync(api, bed)));
        using var alex = await foyer.SignInAsync("alex");
        var page = await alex.GetStringAsync("/potager/garden", Ct);
        Assert.Contains("Tomatoes", page, StringComparison.Ordinal);
        Assert.Contains("Draw the garden", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Not on the map yet", page, StringComparison.Ordinal);
        // There's no map to put it on yet.
        Assert.Equal(["placement"], await (await TryPlaceAsync(api, bed, new { widthCm = 240, lengthCm = 120, placement = new { xCm = 10, yCm = 10 } })).RefusedAsync());

        await api.AreaAsync();
        Assert.Contains("Not on the map yet", await alex.GetStringAsync("/potager/garden", Ct), StringComparison.Ordinal);
        // Its own words are offered as its size, to be looked over.
        page = await alex.GetStringAsync("/potager/garden/edit?bed=" + bed, Ct);
        Assert.Contains("value=\"2.40\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"1.20\"", page, StringComparison.Ordinal);
        Assert.Equal(["width_cm", "length_cm"], await (await TryPlaceAsync(api, bed, new { placement = new { xCm = 10, yCm = 10 } })).RefusedAsync());
    }

    [Fact]
    public async Task Placing_a_bed_gives_back_what_it_replaced()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync();
        await PlaceAsync(api, bed, 200, 200);
        await PlaceAsync(api, bed, 400, 300, 45, width: 240);
        // A new name in between doesn't stop it.
        var now = (await BedAsync(api, bed)).AsObject();
        await PutAsync(api, "beds/" + bed, new { name = "Front fence", revision = (string)now["revision"]! });
        Assert.Equal((400, 300, 45, 240, 100), Where(await BedAsync(api, bed)));

        var last = (await LastAsync(api))!;
        var back = (await UndoAsync(api, last))["bed"]!;
        Assert.Equal(((200, 200, 0, 200, 100), "Front fence"), (Where(back), (string)back["name"]!));
        // Sent twice, once is what counts.
        Assert.Null((await UndoAsync(api, last))["bed"]);
        Assert.Equal((200, 200, 0, 200, 100), Where(await BedAsync(api, bed)));
        // And the one before it: off the map, unmeasured, as it began.
        await UndoAsync(api, (await LastAsync(api))!);
        Assert.Null(Where(await BedAsync(api, bed)));
        Assert.Null(await LastAsync(api));

        // Where it already is changes nothing, so there's nothing to undo.
        await PlaceAsync(api, bed, 200, 200);
        last = (await LastAsync(api))!;
        Assert.Equal("", (string?)(await PlaceAsync(api, bed, 200, 200))["moveId"] ?? "");
        Assert.Equal(last, await LastAsync(api));
    }

    [Fact]
    public async Task Undoing_a_bed_just_drawn_removes_it_unless_somethings_in_it()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await api.BedAsync(also: new { name = "Pot 1", kind = "BED_KIND_POT", widthCm = 40, placement = new { xCm = 100, yCm = 100 } });
        await UndoAsync(api, (await LastAsync(api))!);
        Assert.Empty((await api.ReadAsync("/potager/v1/garden")).All("beds"));

        // Said to be something since it was drawn, it stays; and undoing a move since doesn't bring that back round.
        var herbs = await api.BedAsync(also: new { name = "Pot 9", kind = "BED_KIND_POT", widthCm = 40, placement = new { xCm = 200, yCm = 100 } });
        var drawn = (await LastAsync(api))!;
        var moved = (string)(await api.AddAsync($"/potager/v1/beds/{herbs}:place", new { placement = new { xCm = 300, yCm = 100 } }))["moveId"]!;
        var bed = await BedAsync(api, herbs);
        bed["note"] = "Cracked";
        (await api.PutAsJsonAsync("/potager/v1/beds/" + herbs, bed, Ct)).EnsureSuccessStatusCode();
        await UndoAsync(api, moved);
        Assert.Equal(["id"], await (await api.PostAsJsonAsync($"/potager/v1/garden/moves/{drawn}:undo", new { }, Ct)).RefusedAsync());
        Assert.Equal((200, 100, 0, 40, 40), Where(await BedAsync(api, herbs)));

        var pot = await api.BedAsync(also: new { name = "Pot 1", kind = "BED_KIND_POT", widthCm = 40, placement = new { xCm = 100, yCm = 100 } });
        Assert.Equal((100, 100, 0, 40, 40), Where(await BedAsync(api, pot)));
        await api.PlantingAsync("Basil", pot, 1, 30);
        Assert.Equal(["id"], await (await api.PostAsJsonAsync($"/potager/v1/garden/moves/{await LastAsync(api)}:undo", new { }, Ct)).RefusedAsync());
        Assert.Equal((100, 100, 0, 40, 40), Where(await BedAsync(api, pot)));
    }

    [Fact]
    public async Task Two_phones_moving_different_beds_both_win()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        using var sam = await foyer.ApiAsync("parent");
        var (one, two) = (await api.BedAsync("One"), await api.BedAsync("Two"));
        var (first, second) = ((string)(await BedAsync(api, one))["revision"]!, (string)(await BedAsync(api, two))["revision"]!);
        await Task.WhenAll(PlaceAsync(api, one, 100, 100, revision: first), PlaceAsync(sam, two, 500, 500, revision: second));
        Assert.Equal((100, 100), (Where(await BedAsync(api, one))!.Value.X, Where(await BedAsync(api, one))!.Value.Y));
        Assert.Equal((500, 500), (Where(await BedAsync(api, two))!.Value.X, Where(await BedAsync(api, two))!.Value.Y));
    }

    [Fact]
    public async Task The_same_bed_moved_twice_tells_the_second()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync();
        await PlaceAsync(api, bed, 100, 100);
        var read = (string)(await BedAsync(api, bed))["revision"]!;
        using var alex = await foyer.SignInAsync("alex");
        var form = Fields(await alex.GetStringAsync("/potager/garden/edit?bed=" + bed, Ct));
        await PlaceAsync(api, bed, 300, 300, revision: read);
        Assert.Equal(["revision"], await (await TryPlaceAsync(api, bed, new { placement = new { xCm = 700, yCm = 100 }, revision = read })).RefusedAsync());

        (form["Form.X"], form["Form.Do"]) = ("7.00", "save");
        var page = WebUtility.HtmlDecode(await (await alex.PostAsync("/potager/garden/edit?bed=" + bed, new FormUrlEncodedContent(form), Ct)).Content.ReadAsStringAsync(Ct));
        Assert.Contains("Someone moved this while you had it open.", page, StringComparison.Ordinal);
        // It's drawn as it is now, ready to be moved from there.
        Assert.Contains("translate(300 300)", page, StringComparison.Ordinal);
        Assert.Equal("3.00", Fields(page)["Form.X"]);
        Assert.Equal(300, Where(await BedAsync(api, bed))!.Value.X);
    }

    [Fact]
    public async Task Only_whoever_moved_it_undoes_it_and_only_while_its_there()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync();
        await PlaceAsync(api, bed, 100, 100);
        var mine = (await LastAsync(api))!;
        using var sam = await foyer.SignInAsync("sam");
        var page = await sam.GetStringAsync("/potager/garden/edit?bed=" + bed, Ct);
        Assert.DoesNotContain("id=\"undo\"", page, StringComparison.Ordinal);
        var form = Fields(page);
        form["Form.Do"] = "right";
        Assert.Equal(HttpStatusCode.Redirect, (await sam.PostAsync("/potager/garden/edit?bed=" + bed, new FormUrlEncodedContent(form), Ct)).StatusCode);
        Assert.Equal(105, Where(await BedAsync(api, bed))!.Value.X);
        // Sam's is what's there now, so mine isn't offered, and is refused if it's asked for.
        Assert.Null(await LastAsync(api));
        Assert.Equal(["id"], await (await api.PostAsJsonAsync($"/potager/v1/garden/moves/{mine}:undo", new { }, Ct)).RefusedAsync());

        page = await sam.GetStringAsync("/potager/garden/edit", Ct);
        var theirs = MoveId().Match(page[page.IndexOf("/potager/garden/undo", StringComparison.Ordinal)..]).Groups[1].Value;
        // Another person's move does nothing in my hands.
        Assert.Null((await UndoAsync(api, theirs))["bed"]);
        var undo = Fields(page);
        undo["id"] = theirs;
        Assert.Equal("/potager/garden/edit?bed=" + bed, (await sam.PostAsync("/potager/garden/undo", new FormUrlEncodedContent(undo), Ct)).Headers.Location?.ToString());
        Assert.Equal(100, Where(await BedAsync(api, bed))!.Value.X);
    }

    [Fact]
    public async Task Undoing_waits_its_turn_behind_whoever_holds_the_bed()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync();
        await PlaceAsync(api, bed, 100, 100);
        await PlaceAsync(api, bed, 300, 300);
        var move = (await LastAsync(api))!;
        // Removing a bed holds it, and then what there was to undo of it.
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var removing = await data.OpenConnectionAsync(Ct);
        await using var transaction = await removing.BeginTransactionAsync(Ct);
        async Task DoAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, removing, transaction);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await DoAsync($"SELECT 1 FROM potager.beds WHERE id = '{bed}' FOR UPDATE");
        var undo = UndoAsync(api, move);
        await using var waiting = data.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");
        for (var i = 0; i < 100 && (long)(await waiting.ExecuteScalarAsync(Ct))! == 0; i++) await Task.Delay(50, Ct);
        Assert.Equal(1L, await waiting.ExecuteScalarAsync(Ct));
        await DoAsync($"DELETE FROM potager.beds WHERE id = '{bed}'");
        await transaction.CommitAsync(Ct);
        // There's nothing left to undo, which is no fault.
        Assert.Null((await undo)["bed"]);
    }

    [Fact]
    public async Task Someone_elses_size_is_shown_after_a_clash()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        using var alex = await foyer.SignInAsync("alex");
        var form = Fields(await alex.GetStringAsync("/potager/garden/setup", Ct));
        var area = await AreaAsync(api);
        await PutAsync(api, "areas/" + area["id"], new { name = "Garden", widthCm = 1200, lengthCm = 800, northDeg = 30, revision = (string)area["revision"]! });
        (form["Form.Wide"], form["_handler"]) = ("10", "garden");
        var page = await (await alex.PostAsync("/potager/garden/setup", new FormUrlEncodedContent(form), Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("Someone changed this while you had it open.", page, StringComparison.Ordinal);
        var now = Fields(page);
        Assert.Equal(("12.00", "8.00", "330"), (now["Form.Wide"], now["Form.Long"], now["Form.Degrees"]));
        // Saved as it stands, it's theirs.
        now["_handler"] = "garden";
        Assert.Equal(HttpStatusCode.Redirect, (await alex.PostAsync("/potager/garden/setup", new FormUrlEncodedContent(now), Ct)).StatusCode);
        Assert.Equal(1200, (int)(await AreaAsync(api))["widthCm"]!);
    }

    [Fact]
    public async Task Only_those_who_plan_move_anything()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync();
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await TryPlaceAsync(child, bed, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/potager/v1/areas", new { }, Ct)).StatusCode);
        await child.ReadAsync("/potager/v1/garden");
        using var robin = await foyer.SignInAsync("child-robin");
        foreach (var path in (string[])["edit", "setup"]) Assert.NotEqual(HttpStatusCode.OK, (await robin.GetAsync("/potager/garden/" + path, Ct)).StatusCode);
        Assert.DoesNotContain("/potager/garden/edit", await robin.GetStringAsync("/potager/garden", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_goes_outside_the_garden_or_is_left_there()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = await api.BedAsync();
        Assert.Equal(["width_cm", "placement.x_cm", "placement.turn_deg"], await (await TryPlaceAsync(api, bed, new { widthCm = 9, lengthCm = 100, placement = new { xCm = 901, yCm = 0, turnDeg = 360 } })).RefusedAsync());
        await PlaceAsync(api, bed, 800, 100);
        var area = await AreaAsync(api);
        var (its, revision) = ("areas/" + area["id"], (string)area["revision"]!);
        Assert.Equal(["width_cm"], await (await api.PutAsJsonAsync("/potager/v1/" + its, new { name = "Garden", widthCm = 700, lengthCm = 600, revision }, Ct)).RefusedAsync());
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync("/potager/v1/" + its, new { name = "Garden", widthCm = 1000, lengthCm = 600, revision = "1" }, Ct)).RefusedAsync());
        await PutAsync(api, its, new { name = "Garden", widthCm = 1000, lengthCm = 600, revision });
        // Taken off, it keeps its size, and the garden can be any size.
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { });
        var off = await BedAsync(api, bed);
        Assert.Equal((null, 200), (Where(off), (int)off["widthCm"]!));
    }

    [Fact]
    public async Task The_view_has_no_form_that_moves_a_bed()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await PlaceAsync(api, await api.BedAsync(), 200, 200);
        using var alex = await foyer.SignInAsync("alex");
        var page = await alex.GetStringAsync("/potager/garden", Ct);
        var main = page[page.IndexOf("<main", StringComparison.Ordinal)..page.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.Contains("data-map=\"view\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("method=\"post\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("data-grip", main, StringComparison.Ordinal);
        Assert.Contains("data-grip=\"size\"", await alex.GetStringAsync($"/potager/garden/edit?bed={(string)(await api.ReadAsync("/potager/v1/garden")).All("beds")[0]!["id"]!}", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_says_what_the_map_says()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var box = await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", waterEveryDays = 2, widthCm = 200, lengthCm = 100, placement = new { xCm = 600, yCm = 200 } });
        await api.PlantingAsync("Lettuce", box, 60, -1);
        await api.BedAsync(also: new { name = "Back bed", widthCm = 240, lengthCm = 120, placement = new { xCm = 200, yCm = 200 } });
        await api.BedAsync("Another");
        Assert.Equal(["MARK_NEEDS_WATER", "MARK_READY"], (await BedAsync(api, box)).All("marks").Select(m => (string)m!));
        using var alex = await foyer.SignInAsync("alex");
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/garden", Ct));
        var map = page[page.IndexOf("data-map", StringComparison.Ordinal)..page.IndexOf("<section", StringComparison.Ordinal)];
        Assert.Contains("Box 1, raised bed, 2 × 1 m. Lettuce. Needs water. Ready to pick.", map, StringComparison.Ordinal);
        Assert.Contains("north is to the left", map, StringComparison.Ordinal);
        var list = page[page.IndexOf("<section", StringComparison.Ordinal)..];
        string[] mapped = [.. Title().Matches(map).Select(m => m.Groups[1].Value)], listed = [.. Heading().Matches(list).Select(m => m.Groups[1].Value)];
        Assert.Equal(["Back bed", "Box 1"], mapped);
        // In the map's order, and then what isn't on it.
        Assert.Equal(["Back bed", "Box 1", "Another"], listed.Take(3));
        foreach (var said in (string[])["Raised bed · 2 × 1 m", "Lettuce", "Needs water", "Ready to pick", "Not on the map yet"]) Assert.Contains(said, list, StringComparison.Ordinal);

        // Picked, it's marked no more, as Jobs has it.
        var planting = (string)(await BedAsync(api, box))["growing"]![0]!["plantingId"]!;
        await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantingId = planting, amount = 2, unit = "HARVEST_UNIT_EACH" } });
        Assert.Equal(["MARK_NEEDS_WATER"], (await BedAsync(api, box)).All("marks").Select(m => (string)m!));
    }

    [Fact]
    public async Task The_weather_is_a_line_once_there_is_a_place()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await api.BedAsync();
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("Tell Foyer roughly where home is", await alex.GetStringAsync("/potager/garden", Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("where home is", await robin.GetStringAsync("/potager/garden", Ct), StringComparison.Ordinal);
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && ((string?)(await api.ReadAsync("/potager/v1/garden"))["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        var page = await robin.GetStringAsync("/potager/garden", Ct);
        Assert.Contains("km/h", page, StringComparison.Ordinal);
        Assert.Contains("Weather from just now", page, StringComparison.Ordinal);
        Assert.Contains("Open-Meteo.com", page, StringComparison.Ordinal);
    }

    /// <summary>What a page's bed form would send if nothing were touched.</summary>
    private static Dictionary<string, string> Fields(string page)
    {
        var fields = Input().Matches(page).Select(m => m.Value).Where(i => !i.Contains("type=\"radio\"", StringComparison.Ordinal) || i.Contains("checked", StringComparison.Ordinal))
            .Select(i => (Name: Attribute(i, "name"), Value: Attribute(i, "value"))).Where(f => f.Name.StartsWith("Form.", StringComparison.Ordinal) || f.Name is "_handler" or "__RequestVerificationToken").GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.Last().Value);
        fields["_handler"] = "place";
        return fields;
        static string Attribute(string input, string name) => WebUtility.HtmlDecode(Regex.Match(input, $" {name}=\"([^\"]*)\"").Groups[1].Value);
    }

    [GeneratedRegex("<input[^>]*>")]
    private static partial Regex Input();
    [GeneratedRegex("name=\"id\" value=\"([0-9a-f-]{36})\"")]
    private static partial Regex MoveId();
    [GeneratedRegex("<title>([^,<]+),")]
    private static partial Regex Title();
    [GeneratedRegex("<h2><a [^>]*>([^<]+)</a></h2>")]
    private static partial Regex Heading();
}
