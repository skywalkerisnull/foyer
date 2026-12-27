using System.Net;

namespace Mise.IntegrationTests;

/// <summary>The design system's assets come from our own origin, without a session.</summary>
[Collection(MiseCollection.Third)]
public class StaticAssetsTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_stylesheet_loads_no_third_party_fonts()
    {
        var client = await fixture.ApiClientAsync(null);

        var response = await client.GetAsync("/mise/_assets/css/mise.css", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var css = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("googleapis", css, StringComparison.Ordinal);
        Assert.DoesNotContain("gstatic", css, StringComparison.Ordinal);
    }

    /// <summary>A phone saves them all or none: one missing and nothing opens away from home.</summary>
    [Fact]
    public async Task Every_file_kept_for_offline_is_there()
    {
        var client = await fixture.ApiClientAsync(null);
        var worker = await client.GetStringAsync("/mise/_assets/worker.js", Ct);
        var list = System.Text.RegularExpressions.Regex.Match(worker, @"files: \[(.*?)\.map\(js\)\]", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        var names = System.Text.RegularExpressions.Regex.Matches(list, "'([^']+)'").Select(m => m.Groups[1].Value).ToList();
        Assert.True(names.Count > 10, list);

        foreach (var name in names)
        {
            var path = name.StartsWith('/') ? name : $"/mise/_assets/js/{name}.js";
            Assert.True((await client.GetAsync(path, Ct)).StatusCode == HttpStatusCode.OK, path);
        }
    }

    [Theory]
    [InlineData("/mise/_assets/js/signalr.min.js")]
    [InlineData("/mise/_assets/js/cook-sound.js")]
    [InlineData("/mise/_assets/js/cook-live.js")]
    [InlineData("/mise/_assets/js/kitchen-timers.js")]
    public async Task Cook_mode_scripts_are_served_from_our_own_origin(string path)
    {
        var client = await fixture.ApiClientAsync(null);

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_vendored_signalr_client_names_its_version_and_licence()
    {
        var client = await fixture.ApiClientAsync(null);

        var script = await client.GetStringAsync("/mise/_assets/js/signalr.min.js", Ct);

        var first = script.Split('\n', 2)[0];
        Assert.Matches(@"^/\*! @microsoft/signalr \d+\.\d+\.\d+ · MIT · vendored for ADR-0004 \*/$", first);
        Assert.DoesNotContain("sourceMappingURL", script, StringComparison.Ordinal);
    }
}
