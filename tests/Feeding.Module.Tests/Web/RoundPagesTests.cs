using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>What is round each of Feeding's pages, as today's app has it: six buttons for logging, the last feed, whose it is, and the charts.</summary>
public class RoundPagesTests(Containers containers)
{
    private static string Above(string page) => Regex.Match(page, "(?s)<div class=\"above\">.*?<div id=\"sync-bar\"").Value;
    private static string Beside(string page) => Regex.Match(page, "(?s)<aside class=\"beside\".*?</aside>").Value;
    private static List<string> Kinds(string html) => [.. Regex.Matches(html, "href=\"/feeding/log/([a-z]+)\"").Select(m => m.Groups[1].Value)];

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_six_and_the_last_feed_are_on_every_page(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        Assert.Contains("No feeds yet", Browsing.Words(Above(await browser.PageAsync("/feeding/more"))));
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(2) });
        await api.PutAsync<Baby>("baby", new Baby { Name = "Robin", BirthDate = $"{DateTime.UtcNow.AddDays(-100):yyyy-MM-dd}" });
        foreach (var path in (string[])["today", "timeline", "charts", "charts/sleep", "more", "solids", "foods", "medicines", "formula", "events", "files", "log"])
        {
            var page = await browser.PageAsync("/feeding/" + path);
            Assert.Equal(["feed", "nappy", "sleep", "solids", "dose", "measurement"], Kinds(Above(page)));
            Assert.Matches("Last feed.*2h", Browsing.Words(Above(page)));
            Assert.Matches("Robin.*3 months old", Browsing.Words(Beside(page)));
            // The charts are listed while one of them, or the page of them, is open.
            Assert.Equal(path.StartsWith("charts", StringComparison.Ordinal) ? 10 : 0, Regex.Count(Beside(page), "href=\"/feeding/charts/[a-z]+\""));
        }

        Assert.Matches("href=\"/feeding/charts/sleep\"[^>]*aria-current=\"page\"", Beside(await browser.PageAsync("/feeding/charts/sleep")));
        Assert.Empty(Above(await browser.PageAsync("/")));

        // Someone who may not log is told, and offered nothing.
        await AccessTests.LeaveAsync(app, browser, "feeding.food");
        var looking = Above(await browser.PageAsync("/feeding/more"));
        Assert.Empty(Kinds(looking));
        Assert.Contains("Last feed", Browsing.Words(looking));
    }
}
