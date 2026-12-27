using System.Net;
using System.Text.RegularExpressions;

namespace Prospera.IntegrationTests;

/// <summary>What every page has: its headers, its theme, its navigation and colours from one file.</summary>
[Collection(ProsperaCollection.Name)]
public partial class ShellTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/prospera/overview")]
    [InlineData("/prospera/people")]
    [InlineData("/prospera/week")]
    [InlineData("/prospera/people/add")]
    [InlineData("/prospera/import")]
    public async Task Pages_fit_the_hosts_policy_with_nothing_inline(string url)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var response = await client.GetAsync(url, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotMatch(Inline(), html);
        Assert.True(response.Headers.CacheControl!.NoStore);
        // htmx reads a trigger's filter, or "js:", as code.
        Assert.DoesNotMatch(Evaluated(), html);
    }

    [Fact]
    public async Task Every_page_is_two_taps_away_at_most()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var found = new HashSet<string>();
        foreach (var tab in new Server.ProsperaModule().Info.Tabs)
        {
            found.Add(tab.Path);
            found.UnionWith(LinksIn(await client.ReadPageAsync(tab.Path), "<nav class=\"subtabs\"", "</nav>"));
        }

        Assert.Superset(new HashSet<string>
        {
            "/prospera/overview", "/prospera/week", "/prospera/accounts", "/prospera/transactions", "/prospera/flow", "/prospera/goals", "/prospera/loans", "/prospera/shares", "/prospera/recurring", "/prospera/settle", "/prospera/transfers", "/prospera/reconcile", "/prospera/import",
            "/prospera/forecast", "/prospera/whatif", "/prospera/categories", "/prospera/people", "/prospera/changes", "/prospera/export", "/prospera/profile",
        }, found);
        foreach (var link in found) await client.ReadPageAsync(link);
    }

    [Theory]
    [InlineData("/prospera/week", "Budget", "This week")]
    [InlineData("/prospera/recurring", "Budget", "Bills and income")]
    [InlineData("/prospera/shares", "Accounts", "Shares")]
    [InlineData("/prospera/forecast", "Plan", "Forecast")]
    [InlineData("/prospera/import", "Activity", "Import")]
    [InlineData("/prospera/people", "Home", "People")]
    public async Task A_page_is_lit_in_foyers_tabs_and_in_its_own(string page, string tab, string own)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        var html = await client.ReadPageAsync(page);

        Assert.Equal(own, Current(html, "<nav class=\"subtabs\"", "</nav>"));
        Assert.Contains(new Server.ProsperaModule().Info.Tabs, t => t.Name == tab && (page == t.Path || t.Covers!.Contains(page)));
    }

    /// <summary>PageTop has the token, the icons, the panel and why a form was refused: a page that writes its own heading needs it too.</summary>
    [Fact]
    public void Every_page_that_writes_its_own_title_has_what_goes_at_the_top()
    {
        var pages = Directory.GetFiles(Path.Combine(Root(), "src", "Modules", "Prospera", "Web", "Components"), "*.razor", SearchOption.AllDirectories);

        Assert.Empty(pages.Where(p => OwnTitle().IsMatch(File.ReadAllText(p))).Select(Path.GetFileName));
    }

    [GeneratedRegex(@"</PageTitle>(?!\s*<PageTop\b)")]
    private static partial Regex OwnTitle();

    private static string Part(string html, string from, string to)
    {
        var start = html.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, from);
        return html[start..html.IndexOf(to, start, StringComparison.Ordinal)];
    }

    private static List<string> LinksIn(string html, string from, string to) => [.. MenuLink().Matches(Part(html, from, to)).Select(m => m.Groups[1].Value)];

    private static string? Current(string html, string from, string to) =>
        CurrentLink().Matches(Part(html, from, to)).Select(m => Pages.Words(m.Groups[1].Value).Trim()).SingleOrDefault();

    [Fact]
    public void Only_tokens_css_has_colour_literals()
    {
        var server = Path.Combine(Root(), "src", "Modules", "Prospera");
        var files = Directory.EnumerateFiles(Path.Combine(server, "Web"), "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(server, "assets"), "*", SearchOption.AllDirectories))
            .Where(f => Path.GetExtension(f) is ".css" or ".razor" or ".cs" or ".js" or ".svg" && Path.GetFileName(f) is not "tokens.css")
            .ToList();

        Assert.NotEmpty(files);
        Assert.All(files, file =>
        {
            var colours = Colour().Matches(File.ReadAllText(file)).Select(m => m.Value);
            Assert.True(!colours.Any(), $"{file}: {string.Join(' ', colours)}");
        });
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "Foyer.slnx"))) directory = directory.Parent;
        return directory.FullName;
    }

    [GeneratedRegex("""#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3,4})\b(?![-\w])|\b(?:rgba?|hsla?|hwb|oklch|oklab|lch|lab)\(""")]
    private static partial Regex Colour();

    [GeneratedRegex("""<style|<script(?![^>]*\bsrc="/)|\son\w+=|\shx-on|javascript:|(?:src|href|action)="(?:https?:)?//""", RegexOptions.IgnoreCase)]
    private static partial Regex Inline();

    [GeneratedRegex("""hx-trigger="[^"]*\[|hx-(?:vals|headers)="js:""", RegexOptions.IgnoreCase)]
    private static partial Regex Evaluated();

    [GeneratedRegex("""<a [^>]*href="([^"?#]+)""")]
    private static partial Regex MenuLink();

    [GeneratedRegex("""<a [^>]*aria-current="page"[^>]*>(.*?)</a>""", RegexOptions.Singleline)]
    private static partial Regex CurrentLink();
}
