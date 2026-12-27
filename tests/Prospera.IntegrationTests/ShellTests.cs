using System.Net;
using System.Text.RegularExpressions;

namespace Prospera.IntegrationTests;

/// <summary>What every page has: its headers, its theme, its navigation and colours from one file.</summary>
[Collection(ProsperaCollection.Name)]
public partial class ShellTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/prospera/people", HttpStatusCode.OK)]
    [InlineData("/denied", HttpStatusCode.OK)]
    [InlineData("/no-such-page", HttpStatusCode.NotFound)]
    [InlineData("/_test/fail", HttpStatusCode.InternalServerError)]
    public async Task Pages_have_the_security_headers_and_nothing_inline(string url, HttpStatusCode status)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var response = await client.GetAsync(url, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(status, response.StatusCode);
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy")).Split("; ");
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("script-src 'self'", policy);
        Assert.Contains("style-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains($"form-action 'self' {new Uri(fixture.Issuer).GetLeftPart(UriPartial.Authority)}", policy);
        // Inline is allowed in one place only: style attributes, for bar widths.
        Assert.Equal(["style-src-attr 'unsafe-inline'"], policy.Where(p => p.Contains("unsafe", StringComparison.Ordinal)));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.DoesNotMatch(Inline(), html);
        Assert.Contains("\"allowEval\":false", html);
        Assert.Contains("\"includeIndicatorStyles\":false", html);
    }

    [Fact]
    public async Task Assets_may_be_kept_and_need_no_sign_in()
    {
        using var client = await fixture.ApiClientAsync(null);

        using var font = await client.GetAsync("/fonts/atkinson-hyperlegible-next.woff2", Ct);
        using var css = await client.GetAsync("/css/app.css", Ct);

        Assert.Equal("font/woff2", font.Content.Headers.ContentType!.MediaType);
        Assert.Contains("immutable", font.Headers.CacheControl!.ToString());
        Assert.False(css.Headers.CacheControl!.NoStore);
        Assert.Equal("nosniff", Assert.Single(css.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task The_theme_is_kept_in_a_cookie_and_goes_back_to_the_page()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var token = Token().Match(await client.ReadPageAsync("/prospera/people")).Groups[1].Value;

        async Task<string?> ChooseAsync(string theme, string from)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/theme")
            {
                Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("theme", theme)]),
                Headers = { Referrer = new Uri(from) },
            };
            using var response = await client.SendAsync(request, Ct);
            return response.Headers.Location?.OriginalString;
        }

        Assert.DoesNotContain("data-theme", await client.ReadPageAsync("/prospera/people"));
        Assert.Equal("/prospera/people?a=b", await ChooseAsync("dark", "https://localhost/people?a=b"));
        Assert.Contains("data-theme=\"dark\"", await client.ReadPageAsync("/prospera/people"));
        Assert.Equal("/", await ChooseAsync("auto", "https://elsewhere.example/people"));
        Assert.DoesNotContain("data-theme", await client.ReadPageAsync("/prospera/people"));
    }

    [Fact]
    public async Task Every_page_is_two_taps_away_at_most()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        var html = await client.ReadPageAsync("/prospera/people");
        var areas = LinksIn(html, "<nav class=\"nav\"", "</nav>");
        Assert.Equal(["/", "/prospera/week", "/prospera/accounts", "/prospera/goals", "/prospera/transactions"], areas.Distinct());
        var found = areas.Concat(LinksIn(html, "id=\"you\"", "</header>")).ToHashSet();
        foreach (var area in areas.Distinct())
        {
            var page = await client.ReadPageAsync(area);
            if (area != "/") found.UnionWith(LinksIn(page, "<nav class=\"tabs\"", "</nav>"));
            else Assert.DoesNotContain("<nav class=\"tabs\"", page);
        }

        Assert.Superset(new HashSet<string>
        {
            "/", "/prospera/week", "/prospera/accounts", "/prospera/transactions", "/prospera/flow", "/prospera/goals", "/prospera/loans", "/prospera/shares", "/prospera/recurring", "/prospera/settle", "/prospera/transfers", "/prospera/reconcile", "/prospera/import",
            "/prospera/forecast", "/prospera/whatif", "/prospera/categories", "/prospera/people", "/prospera/changes", "/prospera/export", "/prospera/profile",
        }, found);
        foreach (var link in found) await client.ReadPageAsync(link);
        // Without popovers the same links are on the profile page.
        Assert.Superset(new HashSet<string> { "/prospera/categories", "/prospera/people", "/prospera/changes", "/prospera/export" }, LinksIn(await client.ReadPageAsync("/prospera/profile"), "<main", "</main>").ToHashSet());
    }

    [Theory]
    [InlineData("/prospera/week/settings", "Budget", "This week")]
    [InlineData("/prospera/recurring", "Budget", "Bills and income")]
    [InlineData("/prospera/shares", "Accounts", "Shares")]
    [InlineData("/prospera/forecast/assumptions", "Plan", "Forecast")]
    [InlineData("/prospera/import", "Activity", "Import")]
    [InlineData("/prospera/search", "Home", null)]
    [InlineData("/prospera/net-worth", "Home", null)]
    [InlineData("/prospera/in-and-out", "Home", null)]
    [InlineData("/prospera/attention", "Home", null)]
    [InlineData("/prospera/people", null, null)]
    public async Task A_page_is_lit_in_the_menu_and_in_its_tabs(string page, string? area, string? tab)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        var html = await client.ReadPageAsync(page);

        Assert.Equal(area, Current(html, "<nav class=\"nav\"", "</nav>"));
        Assert.Equal(tab, html.Contains("<nav class=\"tabs\"", StringComparison.Ordinal) ? Current(html, "<nav class=\"tabs\"", "</nav>") : null);
    }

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
        var server = Path.Combine(Root(), "src", "Prospera.Server");
        var tokens = File.ReadAllText(Path.Combine(server, "wwwroot", "css", "tokens.css"));
        var files = Directory.EnumerateFiles(Path.Combine(server, "Web"), "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(server, "wwwroot"), "*", SearchOption.AllDirectories))
            .Where(f => Path.GetExtension(f) is ".css" or ".razor" or ".cs" or ".js" or ".svg" && Path.GetFileName(f) is not ("tokens.css" or "htmx.min.js"))
            .ToList();

        Assert.NotEmpty(files);
        Assert.All(files, file =>
        {
            var colours = Colour().Matches(File.ReadAllText(file)).Select(m => m.Value);
            // The tab's icon is drawn outside any page, so it can't use tokens: it may only repeat their values.
            Assert.All(colours, c => Assert.True(Path.GetFileName(file) == "favicon.svg" && tokens.Contains(c, StringComparison.Ordinal), $"{file}: {c}"));
        });
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "Prospera.slnx"))) directory = directory.Parent;
        return directory.FullName;
    }

    [GeneratedRegex("""#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3,4})\b(?![-\w])|\b(?:rgba?|hsla?|hwb|oklch|oklab|lch|lab)\(""")]
    private static partial Regex Colour();

    [GeneratedRegex("""<style|<script(?![^>]*\bsrc="/)|\son\w+=|\shx-on|javascript:|(?:src|href|action)="(?:https?:)?//""", RegexOptions.IgnoreCase)]
    private static partial Regex Inline();

    [GeneratedRegex("""name="__RequestVerificationToken" value="([^"]+)""")]
    private static partial Regex Token();

    [GeneratedRegex("""<a [^>]*href="([^"?#]+)""")]
    private static partial Regex MenuLink();

    [GeneratedRegex("""<a [^>]*aria-current="page"[^>]*>(.*?)</a>""", RegexOptions.Singleline)]
    private static partial Regex CurrentLink();
}
