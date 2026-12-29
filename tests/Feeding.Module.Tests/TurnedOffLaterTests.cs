using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;

namespace Feeding.Module.Tests;

/// <summary>Turned off, or another child added, between a form being opened and sent; and what's still to be seen of what was recorded together.</summary>
public class TurnedOffLaterTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> LaterAsync(HttpClient browser, string action, Dictionary<string, string> fields)
    {
        using var answer = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, action) { Headers = { { "X-Foyer-Change", Rest.NewId() } }, Content = new FormUrlEncodedContent(fields) }, Ct);
        return $"{(int)answer.StatusCode} {Uri.UnescapeDataString(answer.Headers.Location?.ToString() ?? "")}";
    }

    [Fact]
    public async Task Delete_pressed_after_it_was_turned_off_is_said()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}"), "delete");
        await app.TurnAsync(Switches.Feeds, false);
        using var answer = await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct);
        var words = Browsing.Words(await answer.Content.ReadAsStringAsync(Ct));
        Assert.True(answer.StatusCode == HttpStatusCode.OK && words.Contains("turned off", StringComparison.Ordinal), $"{(int)answer.StatusCode} {words[..Math.Min(400, words.Length)]}");
    }

    [Fact]
    public async Task Solids_kept_on_a_phone_for_two_stay_in_its_queue_when_theyre_off_for_the_other()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/log/solids?baby=1"), "log-solids", ("food_ids", $"{egg.Id}"), ("also_for_ids", $"{second}"), ("notes", "Half of it"));
        await app.TurnAsync(Switches.Solids, false, second);
        var to = await LaterAsync(browser, action, fields);
        Assert.Contains("turned off for Jay", to, StringComparison.Ordinal);
        Assert.Contains("keep=1", to, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_kept_before_forms_said_whose_stays_in_the_queue_once_there_are_two()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/log/nappy"), "log-nappy", ("wet", "2"));
        fields.Remove("baby");
        await ChildrenTests.SecondAsync(api, "Jay");
        var to = await LaterAsync(browser, action, fields);
        using var now = await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct);
        Assert.StartsWith("302", to, StringComparison.Ordinal);
        Assert.Contains("which child", to, StringComparison.Ordinal);
        Assert.Contains("keep=1", to, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.Found, true), (now.StatusCode, now.Headers.Location!.ToString().Contains("unsaid=true", StringComparison.Ordinal)));
        Assert.Contains("nothing was saved", Browsing.Words(await browser.PageAsync(now.Headers.Location.ToString())), StringComparison.Ordinal);
        Assert.Empty((await api.GetAsync<ListNappiesResponse>("nappies?baby_id=1")).Nappies);
    }

    [Fact]
    public async Task Old_form_with_one_child_is_taken()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/log/nappy"), "log-nappy", ("wet", "2"));
        fields.Remove("baby");
        var to = await LaterAsync(browser, action, fields);
        Assert.StartsWith("302", to, StringComparison.Ordinal);
        Assert.DoesNotContain("error=", to, StringComparison.Ordinal);
        Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
    }

    [Fact]
    public async Task Notes_on_a_nappy_recorded_with_a_feed_are_still_listed_when_feeds_are_off()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var nappy = await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Notes = "Orange crystals" });
        await SqlAsync(app, $"""UPDATE "FeedingEntries" SET "IsBF" = true WHERE "Id" = {nappy.Id}""");
        var browser = await app.SignInAsync("sam");
        Assert.Contains("Orange crystals", Browsing.Words(await browser.PageAsync("/feeding/observations?kind=notes")), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Feeds, false);
        Assert.Contains("Orange crystals", Browsing.Words(await browser.PageAsync("/feeding/observations?kind=notes")), StringComparison.Ordinal);
    }

    private static async Task<int> SqlAsync(FeedingApp app, string sql)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(app.Tables);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteNonQueryAsync(Ct);
    }
}
