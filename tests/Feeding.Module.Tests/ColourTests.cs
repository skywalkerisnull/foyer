using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;

namespace Feeding.Module.Tests;

/// <summary>A colour for each child, kept with them, and whose a page and its forms are said to be.</summary>
public class ColourTests(Containers containers)
{
    private static async Task<List<Baby>> AllAsync(HttpClient api) => [.. (await api.GetAsync<ListBabiesResponse>("babies")).Babies];

    private static async Task<(int Id, Baby Baby)> NamedAsync(HttpClient api, string name)
    {
        var first = await api.GetAsync<Baby>("baby?baby_id=1");
        first.Name = name;
        return (1, await api.PutAsync<Baby>("baby?baby_id=1", first));
    }

    [Fact]
    public async Task Each_is_given_one_nobody_has_and_two_the_same_are_told()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Wren");
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        Assert.Equal(["blue", "pink"], (await AllAsync(api)).Select(b => b.Colour));
        var jay = await api.GetAsync<Baby>($"baby?baby_id={second}");
        jay.Colour = "blue";
        await api.PutAsync<Baby>($"baby?baby_id={second}", jay);
        // The other keeps what they've been seen with.
        Assert.Equal(["blue", "blue"], (await AllAsync(api)).Select(b => b.Colour));
        var browser = await app.SignInAsync("sam");
        Assert.Contains("Jay has this colour too.", Browsing.Words(await browser.PageAsync("/feeding/baby?baby=1")), StringComparison.Ordinal);
        jay = await api.GetAsync<Baby>($"baby?baby_id={second}");
        jay.Colour = "red";
        Assert.Contains("colour", (await api.RefusedAsync(HttpMethod.Put, $"baby?baby_id={second}", jay)).Keys);
        // Left out, as it was.
        jay.ClearColour();
        Assert.Equal("blue", (await api.PutAsync<Baby>($"baby?baby_id={second}", jay)).Colour);
    }

    /// <summary>As drawn, which is all there is without the script: one name would be less than a ticked form saves for.</summary>
    [Fact]
    public async Task Where_others_may_be_ticked_Save_names_nobody_as_drawn()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Wren");
        var browser = await app.SignInAsync("sam");
        // With one child there's nobody to tick.
        Assert.Matches(@"<button class=""btn p saves""[^>]*>Save for Wren</button>", await browser.PageAsync("/feeding/log/solids"));
        await ChildrenTests.SecondAsync(api, "Jay");
        await app.SetAsync("feeding.feeds_logged", "food");
        foreach (var path in (string[])["/feeding/log/solids?baby=1", "/feeding/log/solids/panel?baby=1", "/feeding/solids/plan/2031-05-04/lunch?baby=1"])
        {
            var form = await browser.PageAsync(path);
            Assert.Matches(@"<button class=""btn p saves"" data-everyone=""Save (changes )?for""[^>]*>Save</button>", form);
            Assert.Equal(!path.Contains("plan", StringComparison.Ordinal), form.Contains("Only Wren has the milk.", StringComparison.Ordinal));
        }

        // A form no others are offered on goes on naming its child.
        Assert.Contains("Save for Wren", await browser.PageAsync("/feeding/log/feed?baby=1"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_says_and_shows_the_child_it_carries_whatever_was_looked_at_since()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Wren");
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var browser = await app.SignInAsync("sam");
        var form = await browser.PageAsync("/feeding/log/feed?baby=1");
        await browser.PageAsync($"/feeding/today?baby={second}");
        Assert.Contains("Log a feed for Wren", form, StringComparison.Ordinal);
        Assert.Contains("Save for Wren", form, StringComparison.Ordinal);
        Assert.Matches("<form[^>]*data-colour=\"blue\"", form);
        Assert.Matches("class=\"kid-who\" data-colour=\"blue\"", form);
        var panel = await browser.PageAsync($"/feeding/log/feed/panel?baby={second}");
        Assert.Contains("Log a feed for Jay", panel, StringComparison.Ordinal);
        Assert.Matches("kid-band\" data-colour=\"pink\"", panel);
        using var saved = await browser.SubmitAsync(form, "log-feed", ("breast", "true"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);
    }

    [Theory, InlineData("always", 1, true), InlineData("several", 1, false), InlineData("several", 2, true), InlineData("never", 2, false)]
    public async Task Shown_as_the_home_chose_and_the_name_stays(string chosen, int children, bool coloured)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Wren");
        if (children > 1) await ChildrenTests.SecondAsync(api, "Jay");
        await app.SetAsync("feeding.child_colour", chosen);
        var page = await (await app.SignInAsync("sam")).PageAsync("/feeding/today?baby=1");
        Assert.Equal(coloured, page.Contains("data-colour=\"blue\"", StringComparison.Ordinal));
        Assert.Contains("<b>Wren</b>", page, StringComparison.Ordinal);
        // With one there's nothing to change to.
        Assert.Equal(children > 1, page.Contains("aria-label=\"Wren. Change child\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task From_one_childs_record_the_top_bar_goes_to_the_others_list()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Wren");
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var feed = await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Breast = true });
        var page = await (await app.SignInAsync("sam")).PageAsync($"/feeding/timeline/feed/{feed.Id}?baby=1");
        Assert.Matches($"<a class=\"row\" href=\"/feeding/timeline\\?baby={second}\"", page);
    }
}
