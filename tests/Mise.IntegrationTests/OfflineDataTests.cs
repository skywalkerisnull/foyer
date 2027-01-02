using System.Net.Http.Json;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mise.IntegrationTests;

/// <summary>What a phone saves, and the changes it sends later.</summary>
[Collection(MiseCollection.Second)]
public class OfflineDataTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private async Task<HttpClient> ParentAsync() => await fixture.PageClientAsync($"Offline{Guid.NewGuid():N}"[..14]);

    private static async Task<string> TokenAsync(HttpClient client) =>
        Regex.Match(await client.GetStringAsync("/mise/pantry", Ct), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    private static async Task<HttpResponseMessage> AddAsync(HttpClient client, string token, string name, Guid change)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mise/pantry")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["name"] = name, ["location"] = "1" }),
        };
        request.Headers.Add("X-Foyer-Change", change.ToString());
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_change_sent_twice_is_done_once_and_a_failed_one_can_be_sent_again()
    {
        var client = await ParentAsync();
        var name = $"twice{Guid.NewGuid():N}"[..12];
        var change = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(client, "not a token", name, change)).StatusCode);
        var token = await TokenAsync(client);
        await AddAsync(client, token, name, change);
        Assert.Equal(HttpStatusCode.NoContent, (await AddAsync(client, token, name, change)).StatusCode);

        Assert.Single(Regex.Matches(await client.GetStringAsync("/mise/pantry", Ct), $"row__title\">{name}<"));
    }

    /// <summary>A container can stop after recording something and before it's said to be done, and the next one then does it again. The record and the phone's id for it are written together, so the second finds it.</summary>
    [Fact]
    public async Task What_was_recorded_as_a_container_stopped_isnt_recorded_again()
    {
        var client = await ParentAsync();
        var api = await fixture.ApiClientAsync("parent");
        var name = $"stopped{Guid.NewGuid():N}"[..14];
        var made = await api.PostAsJsonAsync("/mise/v1/recipes", new { title = name, servings = 2 }, Ct);
        Assert.True(made.IsSuccessStatusCode, await made.Content.ReadAsStringAsync(Ct));
        var recipe = (string)JsonNode.Parse(await made.Content.ReadAsStringAsync(Ct))!["id"]!;
        var token = await TokenAsync(client);
        await using var data = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        async Task<long> AskAsync(string sql)
        {
            await using var command = data.CreateCommand(sql);
            return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
        }

        async Task TwiceAsync(string url, params (string, string)[] fields) => await TwiceWithAsync(url, null, fields);
        async Task TwiceWithAsync(string url, Func<Task<long>>? between, params (string, string)[] fields)
        {
            var change = Guid.NewGuid();
            for (var time = 0; time < 2; time++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))) };
                request.Headers.Add("X-Foyer-Change", change.ToString());
                using var answer = await client.SendAsync(request, Ct);
                // Done by this one too: it can't know.
                Assert.True((int)answer.StatusCode is 302 or 303, $"{url}: {answer.StatusCode}");
                Assert.DoesNotContain("rror=", answer.Headers.Location!.ToString());
                Assert.Equal(1, await AskAsync($"WITH s AS (UPDATE home.sent_changes SET under_way_at = now() - interval '1 minute' WHERE id = '{change}' RETURNING 1) SELECT count(*) FROM s"));
                if (time == 0 && between is not null) Assert.Equal(1, await between());
            }
        }

        await TwiceAsync("/mise/freezer", ("name", name), ("containers", "9"), ("portions", "10"));
        Assert.Equal(1, await AskAsync($"SELECT count(*) FROM mise.freezer_batches WHERE name = '{name}'"));
        Guid batch;
        await using (var its = data.CreateCommand($"SELECT id FROM mise.freezer_batches WHERE name = '{name}'")) batch = (Guid)(await its.ExecuteScalarAsync(Ct))!;
        await TwiceAsync($"/mise/freezer/{batch}/adjust", ("delta", "-1"));
        Assert.Equal(89, await AskAsync($"SELECT portions FROM mise.freezer_batches WHERE id = '{batch}'"));
        await TwiceAsync($"/mise/recipes/{recipe}/notes", ("text", "Less salt"));
        Assert.Equal(1, await AskAsync($"SELECT count(*) FROM mise.recipe_notes WHERE recipe_id = '{recipe}'"));
        // A meal and a dish of it: two calls. It stops after both, and then between them.
        (string, string)[] meal = [("kind", "recipe"), ("date", "2027-06-05"), ("slot", "4"), ("pick", "r:" + recipe), ("pick", "f:" + batch)];
        await TwiceAsync("/mise/plan/2027-06-05/entries", meal);
        Assert.Equal(1, await AskAsync($"SELECT count(*) FROM mise.meal_entries WHERE title = '{name}' AND with_entry_id IS NULL"));
        Assert.Equal(1, await AskAsync($"SELECT count(*) FROM mise.meal_entries WHERE title = '{name}' AND with_entry_id IS NOT NULL"));
        await AskAsync($"WITH d AS (DELETE FROM mise.meal_entries WHERE title = '{name}' RETURNING id) SELECT count(*) FROM d");
        // What they took from the freezer isn't put back by that, however many are at home.
        const string Full = "UPDATE mise.freezer_batches SET portions = 90 WHERE id = ";
        await AskAsync($"WITH b AS ({Full}'{batch}' RETURNING id) SELECT count(*) FROM b");
        await TwiceWithAsync("/mise/plan/2027-06-05/entries", () => AskAsync($"WITH d AS (DELETE FROM mise.meal_entries WHERE title = '{name}' AND with_entry_id IS NOT NULL RETURNING id), s AS (DELETE FROM mise.sent_changes WHERE id IN (SELECT id FROM d) RETURNING id), b AS ({Full}'{batch}' RETURNING id) SELECT count(*) FROM s"), meal);
        Assert.Equal(1, await AskAsync($"SELECT count(*) FROM mise.meal_entries d JOIN mise.meal_entries m ON d.with_entry_id = m.id WHERE d.title = '{name}' AND m.title = '{name}'"));
        Assert.Equal(2, await AskAsync($"SELECT count(*) FROM mise.meal_entries WHERE title = '{name}'"));
    }

    [Fact]
    public async Task The_data_needs_a_sign_in_and_every_address_it_lists_opens()
    {
        var anonymous = await fixture.ApiClientAsync(null);
        Assert.NotEqual(HttpStatusCode.OK, (await anonymous.GetAsync("/mise/offline/data", Ct)).StatusCode);

        var client = await ParentAsync();
        var data = JsonNode.Parse(await client.GetStringAsync("/mise/offline/data", Ct))!;
        var saves = data["saves"]!.AsArray().Select(s => (string)s!["url"]!).ToList();
        Assert.Contains("/mise/pantry", saves);
        Assert.Equal(saves.Count, saves.Distinct().Count());
        foreach (var url in saves.Where(u => !u.Contains("recipes/", StringComparison.Ordinal)).Concat(saves.Where(u => u.Contains("recipes/", StringComparison.Ordinal)).Take(4)))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_stamp_changes_only_with_what_it_is_for()
    {
        var client = await ParentAsync();
        async Task<Dictionary<string, string>> StampsAsync() => JsonNode.Parse(await client.GetStringAsync("/mise/offline/data", Ct))!["saves"]!.AsArray()
            .ToDictionary(s => (string)s!["url"]!, s => (string)s!["stamp"]!);

        var before = await StampsAsync();
        await AddAsync(client, await TokenAsync(client), $"stamp{Guid.NewGuid():N}"[..12], Guid.NewGuid());
        var after = await StampsAsync();

        Assert.NotEqual(before["/mise/pantry"], after["/mise/pantry"]);
        Assert.Equal(before["/mise/freezer"], after["/mise/freezer"]);
        Assert.Equal(before["/mise/recipes"], after["/mise/recipes"]);
    }

    [Fact]
    public async Task Whats_saved_is_made_again_when_the_home_changes_its_time_zone()
    {
        var client = await ParentAsync();
        using var parent = await fixture.ApiClientAsync("parent");
        async Task<(string Zone, string Today, Dictionary<string, string> Stamps)> DataAsync()
        {
            var data = JsonNode.Parse(await client.GetStringAsync("/mise/offline/data", Ct))!;
            return ((string)data["zone"]!, (string)data["today"]!, data["saves"]!.AsArray().ToDictionary(s => (string)s!["url"]!, s => (string)s!["stamp"]!));
        }

        async Task MoveAsync(string zone) => (await parent.PutAsJsonAsync("/v1/settings/home.time_zone", new { value = zone }, Ct)).EnsureSuccessStatusCode();
        var before = await DataAsync();
        Assert.Equal("Australia/Brisbane", before.Zone);
        try
        {
            // Where it's always the same time as in Brisbane, so it isn't the day that changes them.
            await MoveAsync("Australia/Lindeman");
            var after = await DataAsync();
            Assert.Equal("Australia/Lindeman", after.Zone);
            Assert.Equal(before.Stamps.Keys.Order(), after.Stamps.Keys.Order());
            Assert.All(before.Stamps, s => Assert.NotEqual(s.Value, after.Stamps[s.Key]));

            // A day ahead or behind for most of the day: what's asked for is that day's.
            await MoveAsync("Pacific/Kiritimati");
            Assert.Equal($"{TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati")):yyyy-MM-dd}", (await DataAsync()).Today);
        }
        finally
        {
            await MoveAsync("Australia/Brisbane");
        }

        Assert.Equal(before.Stamps, (await DataAsync()).Stamps);
    }

    [Fact]
    public async Task The_first_page_after_signing_in_sets_the_antiforgery_cookie_even_with_no_form_on_it()
    {
        // Otherwise the pages saved side by side each set their own, and the next form posted is refused.
        var client = await fixture.PageClientAsync("child-" + Guid.NewGuid().ToString("N")[..8]);
        var page = await client.GetAsync("/mise/recipes", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains(page.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [], c => c.StartsWith("__Host-foyer.af=", StringComparison.Ordinal));
    }
}
