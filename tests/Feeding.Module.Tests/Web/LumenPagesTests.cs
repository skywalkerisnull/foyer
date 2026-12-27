using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

public partial class LumenPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("/feeding/lumen/(\\d+)")]
    private static partial Regex Address();

    private static async Task<string> AnsweredAsync(HttpClient browser, string address)
    {
        for (var i = 0; i < 100; i++)
        {
            var page = await browser.PageAsync(address);
            if (!page.Contains("aria-busy=\"true\"", StringComparison.Ordinal)) return page;
            await Task.Delay(100, Ct);
        }

        throw new Xunit.Sdk.XunitException("It's still answering.");
    }

    private static async Task<string> AskAsync(HttpClient browser, string from, string text)
    {
        using var asked = await browser.SubmitAsync(await browser.PageAsync(from), "ask", ("text", text));
        Assert.True(asked.StatusCode == HttpStatusCode.Redirect, await asked.Content.ReadAsStringAsync(Ct));
        return Address().Match(asked.Headers.Location!.OriginalString).Value;
    }

    [Fact]
    public async Task A_question_is_written_looked_over_sent_and_answered_without_javascript()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, ["--Home:TimeZone=Australia/Sydney", .. model.Settings]);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(0.01) });
        var browser = await app.SignInAsync("sam");
        // From a page, with the question written and not sent.
        var link = WebUtility.HtmlDecode(Regex.Match(await browser.PageAsync("/feeding/charts/feeds"), "href=\"(/feeding/lumen/new[^\"]*)\"").Groups[1].Value);
        var page = await browser.PageAsync(link);
        Assert.Contains("feeds", Browsing.Form(page, "ask").Fields["text"], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(model.Asked);
        using (var looked = await browser.SubmitAsync(page, "ask", ("text", "How much <b>milk</b>?"), ("range", "Week"), ("see", "yes")))
        {
            var seen = await looked.Content.ReadAsStringAsync(Ct);
            Assert.Contains("90 mL", seen);
            Assert.Equal(("How much <b>milk</b>?", "Week"), (Browsing.Form(seen, "ask").Fields["text"], Browsing.Form(seen, "ask").Fields["range"]));
        }

        Assert.Empty(model.Asked);
        using (var empty = await browser.SubmitAsync(page, "ask", ("text", " "))) Assert.Contains("Ask something.", await empty.Content.ReadAsStringAsync(Ct));
        var go = new TaskCompletionSource();
        model.Uses("get_feeds", new { }).Says("One bottle.").Waits("**90 mL**", go.Task, " <i>so far</i>.");
        var address = await AskAsync(browser, link, "How much <b>milk</b>?");
        page = await browser.PageAsync(address);
        Assert.Contains("aria-busy=\"true\"", page);
        Assert.Contains("hx-trigger=\"every 1s\"", page);
        // As htmx asks for it.
        using (var piece = await browser.PieceAsync(HttpMethod.Get, address + "/reply", address)) Assert.StartsWith("<div id=\"reply\"", (await piece.Content.ReadAsStringAsync(Ct)).TrimStart());
        // Something else can't be asked meanwhile, and what was typed isn't lost.
        using (var early = await browser.SubmitAsync(page, "ask", ("text", "And sleep?")))
        {
            var refused = await early.Content.ReadAsStringAsync(Ct);
            Assert.Contains("still answering", refused);
            Assert.Equal("And sleep?", Browsing.Form(refused, "ask").Fields["text"]);
        }

        go.SetResult();
        page = await AnsweredAsync(browser, address);
        Assert.Contains("<strong>90 mL</strong> &lt;i&gt;so far&lt;/i&gt;.", page);
        Assert.Contains("How much &lt;b&gt;milk&lt;/b&gt;?", page);
        Assert.Contains("One bottle.", page);
        Assert.Contains("not medical advice", Browsing.Words(page));
        Assert.DoesNotContain("hx-trigger=\"every 1s\"", page);
        Assert.Equal(address, await AskAsync(browser, address, "And sleep?"));
        Assert.Contains("Fine.", await AnsweredAsync(browser, address));
    }

    [Fact]
    public async Task The_log_is_searched_pinned_and_tidied()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        var browser = await app.SignInAsync("sam");
        Assert.Contains("Nothing has been asked yet", await browser.PageAsync("/feeding/lumen"));
        Assert.Contains("href=\"/feeding/lumen\"", await browser.PageAsync("/feeding/more"));
        var one = await AskAsync(browser, "/feeding/lumen/new", "About naps");
        await AnsweredAsync(browser, one);
        await AnsweredAsync(browser, await AskAsync(browser, "/feeding/lumen/new", "About pears"));
        var log = await browser.PageAsync("/feeding/lumen");
        Assert.True(log.IndexOf("About pears", StringComparison.Ordinal) < log.IndexOf("About naps", StringComparison.Ordinal));
        using (await browser.SubmitAsync(await browser.PageAsync(one), "pin")) { }
        log = await browser.PageAsync("/feeding/lumen");
        Assert.True(log.IndexOf("About pears", StringComparison.Ordinal) > log.IndexOf("About naps", StringComparison.Ordinal));
        Assert.Contains("Pinned", log);
        log = await browser.PageAsync("/feeding/lumen?q=pears");
        Assert.DoesNotContain("About naps", log);
        using var deleted = await browser.SubmitAsync(await browser.PageAsync(one), "delete");
        log = await browser.PageAsync(deleted.Headers.Location!.OriginalString);
        Assert.DoesNotContain("About naps", log);
        using (await browser.SubmitAsync(log, "undo")) { }
        Assert.Contains("About naps", await browser.PageAsync("/feeding/lumen"));
        using var gone = await browser.GetAsync("/feeding/lumen/9999", Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task A_draft_is_ticked_and_confirmed_by_someone_who_may()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone });
        model.Uses("propose_event", new { events = new[] { new { category = "Milestone", title = "First laugh" }, new { category = "Health", title = "Fever" } } });
        var address = await AskAsync(browser, "/feeding/lumen/new", "Log these");
        var page = await AnsweredAsync(browser, address);
        Assert.Contains("Perhaps there already", page);
        // Only what isn't likely there already is ticked.
        Assert.Equal("2", Browsing.Form(page, "draft").Fields["row_ids"]);
        using (var none = await browser.SubmitAsync(page, "draft", ("row_ids", null))) Assert.Contains("Choose at least one", await browser.PageAsync(none.Headers.Location!.OriginalString));

        await AccessTests.LeaveAsync(app, browser, "feeding.lumen", "feeding.food");
        using (var refused = await browser.SubmitAsync(page, "draft")) Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.DoesNotContain("value=\"draft\"", await browser.PageAsync(address));
        Assert.Single((await api.GetAsync<ListEventsResponse>("events")).Events);
        await AccessTests.LeaveAsync(app, browser, "feeding.log");
        // Without Lumen itself, what was said can be read and nothing is offered.
        var read = await browser.PageAsync(address);
        Assert.Contains("Log these", read);
        Assert.DoesNotContain("method=\"post\"", read[read.IndexOf("id=\"main\"", StringComparison.Ordinal)..]);
        using (var refused = await browser.GetAsync("/feeding/lumen/new", Ct)) Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.DoesNotContain("/feeding/lumen/new", await browser.PageAsync("/feeding/today"));

        await AccessTests.LeaveAsync(app, browser, "feeding.log", "feeding.lumen");
        using var saved = await browser.SubmitAsync(await browser.PageAsync(address), "draft");
        page = await browser.PageAsync(saved.Headers.Location!.OriginalString);
        Assert.Contains("Logged 1 event.", page);
        Assert.DoesNotContain("value=\"draft\"", page);
        Assert.Equal(["Fever", "First laugh"], (await api.GetAsync<ListEventsResponse>("events")).Events.Select(e => e.Title).Order());
    }

    [Fact]
    public async Task An_answer_that_never_came_is_said_and_asked_for_again()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        var browser = await app.SignInAsync("sam");
        model.Fails();
        var address = await AskAsync(browser, "/feeding/lumen/new", "Well?");
        var page = await AnsweredAsync(browser, address);
        Assert.Contains("didn't finish", WebUtility.HtmlDecode(page));
        using (await browser.SubmitAsync(page, "again")) { }
        Assert.Contains("Fine.", await AnsweredAsync(browser, address));
    }

    [Fact]
    public async Task Turned_off_it_isnt_offered_and_the_page_says_so()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        foreach (var path in (string[])["today", "solids", "timeline?view=list", "charts/sleep"]) Assert.DoesNotContain("/feeding/lumen", await browser.PageAsync("/feeding/" + path));
        Assert.Contains("Lumen is turned off", await browser.PageAsync("/feeding/lumen"));
        var page = await browser.PageAsync("/feeding/lumen/new");
        Assert.Contains("Lumen is turned off", page);
        Assert.DoesNotContain("value=\"ask\"", page);
    }
}
