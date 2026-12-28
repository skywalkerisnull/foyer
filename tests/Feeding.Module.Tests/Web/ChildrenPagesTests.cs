using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>A page shows one child's records, and what's sent from it is theirs, whatever has been looked at since.</summary>
public class ChildrenPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Baby(string html, string form) => Browsing.Form(html, form).Fields.GetValueOrDefault("baby") ?? "none";

    [Fact]
    public async Task With_one_child_a_form_says_whose_it_is_and_nothing_else_does()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var browser = await app.SignInAsync("sam");
        var home = await browser.PageAsync("/feeding/today");
        Assert.DoesNotContain("?baby=", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Wren", await browser.PageAsync("/"), StringComparison.Ordinal);
        var page = await browser.PageAsync("/feeding/log/feed");
        Assert.Equal("1", Baby(page, "log-feed"));
        // One kept on a phone from before a second was added is still the first's.
        var second = await ChildrenTests.SecondAsync(api);
        using var late = await browser.SubmitAsync(page, "log-feed", ("breast_minutes", "12"));
        Assert.Equal(HttpStatusCode.Redirect, late.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
    }

    [Fact]
    public async Task What_a_form_carries_counts_and_not_what_was_looked_at_last()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var browser = await app.SignInAsync("sam");
        // Nothing said yet: the first.
        Assert.Equal("1", Baby(await browser.PageAsync("/feeding/log/feed"), "log-feed"));
        var theirs = await browser.PageAsync($"/feeding/log/feed?baby={second}");
        Assert.Equal($"{second}", Baby(theirs, "log-feed"));
        // Remembered.
        Assert.Equal($"{second}", Baby(await browser.PageAsync("/feeding/log/feed"), "log-feed"));
        // Another tab goes back to the first, and then this one's form is sent.
        await browser.PageAsync("/feeding/today?baby=1");
        using var saved = await browser.SubmitAsync(theirs, "log-feed", ("breast_minutes", "12"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);

        // One that carries none is refused, whatever its address and the cookie say.
        var (_, fields) = Browsing.Form(theirs, "log-feed", ("breast_minutes", "17"), ("baby", null));
        using var refused = await browser.PostAsync("/feeding/log/feed?baby=1", new FormUrlEncodedContent(fields), Ct);
        var again = await browser.PageAsync(refused.Headers.Location!.ToString());
        Assert.Contains("nothing was saved", Browsing.Words(again), StringComparison.Ordinal);
        Assert.Contains($"/feeding/log/feed?baby={second}", again, StringComparison.Ordinal);
        // From a phone's queue it's said in the address, which is where the queue looks.
        using var late = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/feeding/log/feed") { Headers = { { "X-Foyer-Change", Rest.NewId() } }, Content = new FormUrlEncodedContent(fields) }, Ct);
        Assert.Contains("error=", late.Headers.Location!.ToString(), StringComparison.Ordinal);
        using var panel = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/feed/panel", "/feeding/today", fields);
        Assert.False(panel.Headers.Contains("HX-Redirect"));
        Assert.Equal(1, (await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds.Count + (await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds.Count);
    }

    [Fact]
    public async Task A_page_keeping_itself_up_to_date_isnt_someone_choosing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222 });
        var browser = await app.SignInAsync("sam");
        Assert.Contains("data-baby=\"1\"", await browser.PageAsync("/feeding/today?baby=1"), StringComparison.Ordinal);
        using var live = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/feeding/today?baby={second}") { Headers = { { "X-Foyer-Live", "1" } } }, Ct);
        Assert.Contains("222", await live.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var after = await browser.PageAsync("/feeding/today");
        Assert.Contains("data-baby=\"1\"", after, StringComparison.Ordinal);
        Assert.DoesNotContain("222", after, StringComparison.Ordinal);
        // What opens from a page is for the page's child.
        Assert.Contains($"/feeding/log/feed/panel?baby={second}", await browser.PageAsync($"/feeding/today?baby={second}"), StringComparison.Ordinal);
        // One that isn't there isn't quietly another.
        using var nobody = await browser.GetAsync("/feeding/today?baby=99", Ct);
        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
    }

    [Fact]
    public async Task What_needs_a_look_goes_child_by_child()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var browser = await app.SignInAsync("sam");
        Assert.Contains("Vitamin D, not given yet", Browsing.Words(await browser.PageAsync("/")), StringComparison.Ordinal);
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        // Both at once, each of them their own.
        var both = await browser.PageAsync("/");
        // The card is about one of them, though these go through both as it's made.
        Assert.Contains("Feeding, Wren", Browsing.Words(both), StringComparison.Ordinal);
        foreach (var (name, id) in new[] { ("Wren", 1), ("Jay", second) })
        {
            Assert.Contains($"Vitamin D for {name}, not given yet", Browsing.Words(both), StringComparison.Ordinal);
            Assert.Contains($"/feeding/log/feed?baby={id}", both, StringComparison.Ordinal);
        }

        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Breast = true, VitaminD = true });
        var one = Browsing.Words(await browser.PageAsync("/"));
        Assert.DoesNotContain("Vitamin D for Wren", one, StringComparison.Ordinal);
        Assert.Contains("Vitamin D for Jay", one, StringComparison.Ordinal);
    }

    /// <summary>One that forgot would be refused as soon as there are two, or be another's.</summary>
    [Fact]
    public void Every_form_thats_sent_carries_the_child()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "buf.yaml"))) root = Path.GetDirectoryName(root)!;
        var web = Path.Combine(root, "src/Modules/Feeding.Module/Web");
        var forms = Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories).SelectMany(f => Regex.Matches(File.ReadAllText(f), "<form method=\"post\".*?</form>", RegexOptions.Singleline).Select(m => (File: Path.GetFileName(f), m.Value))).ToList();
        Assert.True(forms.Count >= 15, $"{forms.Count}");
        Assert.All(forms, f => Assert.True(f.Value.Contains("<Whose />", StringComparison.Ordinal), f.File));
    }
}
