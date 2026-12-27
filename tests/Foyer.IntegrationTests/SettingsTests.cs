using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Foyer.Tests;

/// <summary>ADR-0008: the household's settings, changed in one place and in use wherever a part runs.</summary>
public sealed class SettingsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    private static async Task<JsonElement> ReadAsync(HttpClient http, string id) =>
        (await http.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == id);

    private static async Task<HttpStatusCode> SetAsync(HttpClient http, string id, string? value) => (await http.PutAsJsonAsync("/v1/settings/" + id, new { value }, Ct)).StatusCode;

    private static async Task UntilAsync(HttpClient http, string path, Func<string, bool> right)
    {
        var last = "";
        for (var i = 0; i < 40; i++)
        {
            if (right(last = await http.GetStringAsync(path, Ct))) return;
            await Task.Delay(150, Ct);
        }

        Assert.Fail(last);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_change_is_in_use_wherever_the_part_runs_without_a_restart(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        await parent.GetAsync("/v1/people/me/access", Ct);
        Assert.StartsWith("4 seats, ", await parent.GetStringAsync("/alpha/v1/table", Ct));

        Assert.Equal(HttpStatusCode.OK, await SetAsync(parent, "alpha.specials", "true"));
        Assert.Equal(HttpStatusCode.OK, await SetAsync(parent, "alpha.seats", "6"));
        Assert.Equal(HttpStatusCode.OK, await SetAsync(parent, "home.time_zone", "Australia/Perth"));
        await UntilAsync(parent, "/alpha/v1/table", t => t == "6 seats, specials, Australia/Perth");
        var seats = await ReadAsync(parent, "alpha.seats");
        Assert.Equal(("6", "4"), (seats.GetProperty("value").GetString(), seats.GetProperty("usualValue").GetString()));
        Assert.True(seats.TryGetProperty("changedAt", out _));

        // The usual again is no choice at all.
        Assert.Equal(HttpStatusCode.OK, await SetAsync(parent, "alpha.seats", "4"));
        await UntilAsync(parent, "/alpha/v1/table", t => t.StartsWith("4 seats", StringComparison.Ordinal));
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var kept = data.CreateCommand("SELECT value IS NULL FROM home.settings WHERE id = 'alpha.seats'");
        Assert.Equal(true, await kept.ExecuteScalarAsync(Ct));
    }

    /// <summary>What a container was started with is what's usual, and what's chosen goes over it.</summary>
    [Fact]
    public async Task What_the_container_was_given_is_whats_usual()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Alpha:Seats=8", "--Alpha:Style=nonsense");
        using var parent = await foyer.ApiAsync("parent");
        Assert.Equal("8", (await ReadAsync(parent, "alpha.seats")).GetProperty("usualValue").GetString());
        Assert.Equal("roast", (await ReadAsync(parent, "alpha.style")).GetProperty("value").GetString());
        await SetAsync(parent, "alpha.seats", "2");
        Assert.StartsWith("2 seats", await parent.GetStringAsync("/alpha/v1/table", Ct));
        await SetAsync(parent, "alpha.seats", "8");
        Assert.StartsWith("8 seats", await parent.GetStringAsync("/alpha/v1/table", Ct));
    }

    /// <summary>Something a container was given that a setting can't be isn't used, so the page never shows one thing while another holds.</summary>
    [Fact]
    public async Task Nonsense_given_to_a_container_is_passed_over()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Alpha:Seats=99", "--Home:TimeZone=Nowhere/Land", "--Assistants:On=");
        using var parent = await foyer.ApiAsync("parent");
        Assert.Equal("4 seats, Australia/Brisbane", await parent.GetStringAsync("/alpha/v1/table", Ct));
        var browser = await foyer.SignInAsync("alex");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/settings", Ct)).StatusCode);
        Assert.Equal("true", (await ReadAsync(parent, "home.assistants")).GetProperty("value").GetString());
    }

    /// <summary>An older container has the part: what's usual there isn't known, so nothing is claimed or kept.</summary>
    [Fact]
    public async Task A_setting_its_part_hasnt_started_with_waits_for_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var older = data.CreateCommand("DELETE FROM home.settings WHERE id = 'alpha.seats'")) await older.ExecuteNonQueryAsync(Ct);
        Assert.DoesNotContain("alpha.seats", await parent.GetStringAsync("/v1/settings", Ct));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(parent, "alpha.seats", "5"));
    }

    /// <summary>Kept by an older version and no longer possible: what the front was given holds in every container.</summary>
    [Fact]
    public async Task A_choice_that_cant_be_any_more_leaves_whats_usual()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true, null, "--Home:TimeZone=Australia/Perth");
        using var parent = await foyer.ApiAsync("parent");
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var odd = data.CreateCommand("UPDATE home.settings SET value = 'Mars/Olympus' WHERE id = 'home.time_zone'; UPDATE home.settings SET value = 'true' WHERE id = 'alpha.specials'")) await odd.ExecuteNonQueryAsync(Ct);
        await UntilAsync(parent, "/alpha/v1/table", t => t.EndsWith("specials, Australia/Perth", StringComparison.Ordinal));
        Assert.Equal("Australia/Perth", (await ReadAsync(parent, "home.time_zone")).GetProperty("value").GetString());
    }

    [Fact]
    public async Task Only_adults_change_them_and_only_to_what_they_can_be()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync("/v1/settings", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(child, "alpha.seats", "5"));
        foreach (var (id, value) in new[] { ("alpha.seats", "13"), ("alpha.seats", "many"), ("alpha.specials", "perhaps"), ("alpha.style", "Roasts"), ("home.time_zone", "Mars/Olympus"), ("home.time_zone", "E. Australia Standard Time"), ("home.time_zone", "localtime"), ("alpha.motto", "two\nlines"), ("alpha.motto", null) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(parent, id, value));
        }

        Assert.Equal(HttpStatusCode.NotFound, await SetAsync(parent, "Auth:Authority", "https://example.com"));
        // One no version here knows, or can't have any more, changes nothing.
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var odd = data.CreateCommand("INSERT INTO home.settings (id, value) VALUES ('Auth:Authority', 'x'); UPDATE home.settings SET value = '99' WHERE id = 'alpha.seats'; UPDATE home.settings SET value = 'true' WHERE id = 'alpha.specials'")) await odd.ExecuteNonQueryAsync(Ct);
        await UntilAsync(parent, "/alpha/v1/table", t => t.StartsWith("4 seats, specials", StringComparison.Ordinal));
        Assert.Equal("4", (await ReadAsync(parent, "alpha.seats")).GetProperty("value").GetString());
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Assistants_turned_off_can_do_nothing(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var helper = await foyer.AssistantAsync("parent");
        async Task<HttpStatusCode> KnockAsync()
        {
            using var hello = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json") };
            hello.Headers.Accept.ParseAdd("application/json, text/event-stream");
            return (await helper.SendAsync(hello, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await KnockAsync());
        await SetAsync(parent, "home.assistants", "false");
        Assert.Equal(HttpStatusCode.Unauthorized, await KnockAsync());
        await SetAsync(parent, "home.assistants", "true");
        Assert.Equal(HttpStatusCode.OK, await KnockAsync());
    }
}
