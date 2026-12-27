using System.Net;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>The plus among the tabs: something can be logged from any of Feeding's pages.</summary>
public class PlusTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory, InlineData(false), InlineData(true)]
    public async Task Its_on_every_page_for_whoever_may_log(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        var browser = await app.SignInAsync("sam");
        foreach (var path in (string[])["today", "timeline", "charts", "charts/sleep", "more", "solids", "medicines", "formula", "log"])
        {
            Assert.Matches("<nav class=\"tabs\"[^>]*>.*<a class=\"tab plus\" href=\"/feeding/log\" data-panel", (await browser.PageAsync("/feeding/" + path)).ReplaceLineEndings(""));
        }

        // And the camera is one tap away, as in today's app.
        Assert.Matches("<nav class=\"tabs\"[^>]*>.*<a class=\"tab\" href=\"/feeding/camera\"", (await browser.PageAsync("/feeding/today")).ReplaceLineEndings(""));
        Assert.DoesNotContain("tab plus", await browser.PageAsync("/"));
        // Without JavaScript it's a page, and with it a sheet of the same.
        using var piece = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/panel", "/feeding/charts");
        foreach (var html in (string[])[await browser.PageAsync("/feeding/log"), await piece.Content.ReadAsStringAsync(Ct)])
        {
            foreach (var kind in (string[])["feed", "nappy", "sleep", "solids", "dose", "measurement", "event", "reaction"]) Assert.Contains($"href=\"/feeding/log/{kind}\"", html);
        }

        await AccessTests.LeaveAsync(app, browser, "feeding.food");
        Assert.DoesNotContain("tab plus", await browser.PageAsync("/feeding/charts"));
        using var page = await browser.GetAsync("/feeding/log", Ct);
        using var panel = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/panel", "/feeding/charts");
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (page.StatusCode, panel.StatusCode));
    }
}
