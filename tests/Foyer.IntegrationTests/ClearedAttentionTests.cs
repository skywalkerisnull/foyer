using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.StandIns;
using Npgsql;

namespace Foyer.Tests;

/// <summary>"Needs a look", cleared: each person's own list, and nobody's work.</summary>
public sealed partial class ClearedAttentionTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    private static readonly AttentionItem Filter = new("Clean the filter", "Due today", "/delta/filter", "How", "2026-12-27");
    private static readonly AttentionItem Hoses = new("Check the hoses", "Due today", "/delta/hoses", "How", "2026-12-27");
    private static readonly AttentionItem Tap = new("Fix the tap", "It drips", "/delta/tap");

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private Task<Arrangement> StartAsync(bool split, Delta.Board board) => Arrangement.StartAsync(services, split, ["alpha", "delta"], () => [new Alpha(), new Delta(board)], null);

    private static async Task<(string[] Waiting, string[] Cleared, string[] Keys)> ReadAsync(HttpClient who)
    {
        var all = await who.GetFromJsonAsync<JsonElement>("/v1/attention", Ct);
        string[] Each(string list, string what) => [.. all.GetProperty(list).EnumerateArray().Select(i => i.GetProperty(what).GetString()!)];
        return (Each("items", "title"), Each("cleared", "title"), Each("items", "key"));
    }

    private static async Task ClearAsync(HttpClient who, params string[] keys) => (await who.PostAsJsonAsync("/v1/attention:clear", new { keys }, Ct)).EnsureSuccessStatusCode();

    /// <summary>What's posted by the button that says this, as its page has it.</summary>
    private static async Task PressAsync(HttpClient browser, string page, string button)
    {
        var form = Assert.Single(Regex.Matches(page, "<form[^>]*action=\"(/attention/[^\"]+)\".*?</form>", RegexOptions.Singleline), f => f.Value.Contains(button, StringComparison.Ordinal));
        using var done = await browser.PostAsync(form.Groups[1].Value, new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(form.Value).Groups[1].Value),
            .. Regex.Matches(form.Value, "name=\"key\" value=\"([^\"]+)\"").Select(k => KeyValuePair.Create("key", k.Groups[1].Value))]), Ct);
        Assert.Equal((HttpStatusCode.Redirect, "/attention"), (done.StatusCode, done.Headers.Location?.ToString()));
    }

    /// <summary>The bell, Home, the page and the API say the same, at once and with nothing kept.</summary>
    private static async Task AgreeAsync(HttpClient browser, params string[] waiting)
    {
        using var count = await browser.GetAsync("/attention/count", Ct);
        Assert.True(count.Headers.CacheControl?.NoStore);
        Assert.Null(count.Headers.ETag);
        var (bell, home, page) = (await count.Content.ReadAsStringAsync(Ct), await browser.GetStringAsync("/", Ct), await browser.GetStringAsync("/attention", Ct));
        if (waiting.Length == 0) Assert.Equal("", bell); else Assert.StartsWith($"<b>{waiting.Length}<", bell);
        foreach (var each in new[] { Filter, Hoses, Tap })
        {
            Assert.Equal(waiting.Contains(each.Title), home.Contains(each.Title, StringComparison.Ordinal));
            Assert.Equal(waiting.Contains(each.Title), page.Contains($"<strong>{each.Title}</strong>", StringComparison.Ordinal));
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Clearing_putting_back_and_the_bell_go_together_and_are_one_persons(bool split)
    {
        var board = new Delta.Board { Waiting = [Filter, Hoses] };
        await using var foyer = await StartAsync(split, board);
        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        await AgreeAsync(alex, Filter.Title, Hoses.Title);

        var page = await alex.GetStringAsync("/attention", Ct);
        Assert.Contains("It doesn't mark it done.", WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        await PressAsync(alex, page, "Clear: Clean the filter");
        await AgreeAsync(alex, Hoses.Title);
        await AgreeAsync(sam, Filter.Title, Hoses.Title);

        // "Clear all" is what was on the page, and not what came while it was open.
        board.Waiting = [Filter, Hoses];
        page = await sam.GetStringAsync("/attention", Ct);
        board.Waiting = [Filter, Hoses, Tap];
        await PressAsync(sam, page, "Clear all");
        await AgreeAsync(sam, Tap.Title);
        await AgreeAsync(alex, Hoses.Title, Tap.Title);

        page = await sam.GetStringAsync("/attention", Ct);
        await PressAsync(sam, page, "Put back 2 cleared");
        // Pressed twice, it's put back once.
        await PressAsync(sam, page, "Put back 2 cleared");
        await AgreeAsync(sam, Filter.Title, Hoses.Title, Tap.Title);
        await AgreeAsync(alex, Hoses.Title, Tap.Title);

        // Only a hash is kept.
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var kept = data.CreateCommand("SELECT string_agg(c::text, ' ') FROM home.cleared_attention c");
        Assert.DoesNotContain("filter", (string)(await kept.ExecuteScalarAsync(Ct))!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task It_comes_back_when_its_due_again_and_when_it_happens_again()
    {
        var board = new Delta.Board { Waiting = [Filter, Tap] };
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        await ClearAsync(alex, (await ReadAsync(alex)).Keys);
        board.Waiting = [Filter with { Detail = "Was due yesterday" }, Tap];
        Assert.Equal((0, 2), await ReadAsync(alex) is var a ? (a.Waiting.Length, a.Cleared.Length) : default);
        board.Waiting = [Filter with { Occasion = "2027-03-27" }, Tap with { Detail = "It pours" }];
        Assert.Equal([Filter.Title, Tap.Title], (await ReadAsync(alex)).Waiting);

        // Gone from the part's answer, it's forgotten: the same words later are something new.
        board.Waiting = [Tap];
        await ClearAsync(alex, (await ReadAsync(alex)).Keys);
        board.Waiting = [];
        Assert.Empty((await ReadAsync(alex)).Cleared);
        board.Waiting = [Tap];
        Assert.Equal([Tap.Title], (await ReadAsync(alex)).Waiting);
    }

    [Fact]
    public async Task A_part_thats_away_loses_nothing_of_what_was_cleared()
    {
        var board = new Delta.Board { Waiting = [Filter] };
        await using var foyer = await StartAsync(true, board);
        using var alex = await foyer.ApiAsync("parent");
        await ClearAsync(alex, (await ReadAsync(alex)).Keys);
        await foyer.StopOneAsync("delta");
        Assert.Contains("delta", await alex.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);
        await foyer.StartOneAsync("delta");
        await Arrangement.SettleAsync();
        Assert.Equal((0, 1), await ReadAsync(alex) is var a ? (a.Waiting.Length, a.Cleared.Length) : default);
    }

    [Fact]
    public async Task Pressed_many_times_at_once_nothing_fails()
    {
        var board = new Delta.Board { Waiting = [.. Enumerable.Range(0, 30).Select(i => Tap with { Title = $"Tap {i}" })] };
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        // Not one of the household's people until now: the first of these makes them one.
        var keys = (await ReadAsync(alex)).Keys;
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => ClearAsync(alex, i % 2 == 0 ? keys : [.. keys.Reverse(), keys[0]])));
        Assert.Empty((await ReadAsync(alex)).Waiting);
        // Putting back, clearing and forgetting, all together.
        await Task.WhenAll(Enumerable.Range(0, 24).Select(async i =>
        {
            if (i == 12) board.Waiting = [];
            using var done = i % 3 == 2 ? await alex.GetAsync("/v1/attention", Ct) : await alex.PostAsJsonAsync(i % 3 == 0 ? "/v1/attention:clear" : "/v1/attention:putBack", new { keys }, Ct);
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        }));
    }

    [Fact]
    public async Task Whats_old_goes_everyones_and_only_keys_are_taken()
    {
        var board = new Delta.Board { Waiting = [Filter, Tap] };
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        using var sam = await foyer.SignInAsync("sam");
        var keys = (await ReadAsync(alex)).Keys;
        await PressAsync(sam, await sam.GetStringAsync("/attention", Ct), "Clear all");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using (var age = data.CreateCommand("UPDATE home.cleared_attention SET at = now() - interval '61 days'")) Assert.Equal(2, await age.ExecuteNonQueryAsync(Ct));
        await ClearAsync(alex, keys[0]);
        await using (var left = data.CreateCommand("SELECT count(*) FROM home.cleared_attention")) Assert.Equal(1L, await left.ExecuteScalarAsync(Ct));

        foreach (var wrong in new[] { [], ["Clean the filter"], [keys[0], "delta.no"], Enumerable.Repeat(keys[0], 501).ToArray() })
        {
            using var refused = await alex.PostAsJsonAsync("/v1/attention:clear", new { keys = wrong }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using var nobody = await foyer.SignInAsync("norole-x");
        using var closed = await nobody.PostAsync("/attention/clear", new FormUrlEncodedContent([new("key", keys[0])]), Ct);
        Assert.NotEqual("/attention", closed.Headers.Location?.ToString());
    }

    /// <summary>A part may tell an assistant less than its person. What's missing from that isn't gone, and what it can't look in it can't clear.</summary>
    [Fact]
    public async Task An_assistant_looking_forgets_nothing()
    {
        var board = new Delta.Board { Waiting = [Filter] };
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        await ClearAsync(alex, (await ReadAsync(alex)).Keys);
        await using (var data = NpgsqlDataSource.Create(foyer.Database))
        await using (var let = data.CreateCommand("INSERT INTO home.assistant_grants (person_id, assistant, part, may_change, until, given_at) SELECT id, 'helper', 'delta', false, now() + interval '1 day', now() FROM home.people")) await let.ExecuteNonQueryAsync(Ct);
        await using var helper = await Foyer.IntegrationTests.AssistantTests.ConnectAsync(foyer, "parent");
        var looked = await helper.CallToolAsync("needs_a_look", cancellationToken: Ct);
        Assert.NotEqual(true, looked.IsError);
        Assert.Equal((0, 1), await ReadAsync(alex) is var a ? (a.Waiting.Length, a.Cleared.Length) : default);
        // It hasn't been let change Foyer's own.
        Assert.True((await helper.CallToolAsync("put_back_needs_a_look", new Dictionary<string, object?> { ["keys"] = new[] { "delta.x" } }, cancellationToken: Ct)).IsError);
    }

    [Fact]
    public void Everything_about_needs_a_look_has_a_tool()
    {
        var covered = typeof(Foyer.Host.FoyerApp).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttributes(typeof(RpcAttribute), false).Cast<RpcAttribute>()).SelectMany(a => a.Names).ToHashSet();
        Assert.Superset(new HashSet<string> { "ListAttention", "ClearAttention", "PutBackAttention" }, covered);
    }
}
