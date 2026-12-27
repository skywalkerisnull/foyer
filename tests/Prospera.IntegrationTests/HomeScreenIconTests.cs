using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prospera.IntegrationTests;

/// <summary>Adding Prospera to a phone's home screen: the phone asks for the icons itself, without the session.</summary>
[Collection(ProsperaCollection.Name)]
public partial class HomeScreenIconTests(ProsperaFixture fixture)
{
    [Theory]
    [InlineData("/apple-touch-icon.png")]
    [InlineData("/apple-touch-icon-precomposed.png")]
    [InlineData("/favicon.ico")]
    [InlineData("/icons/apple-touch-icon.png")]
    public async Task Icons_are_public_pngs(string path)
    {
        var client = await fixture.ApiClientAsync(null);
        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Pages_name_a_png_for_the_home_screen_and_a_manifest_whose_icons_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await fixture.PageClientAsync(ProsperaFixture.NewSubject("alex"));
        var html = await page.GetStringAsync("/prospera/people", ct);
        var anonymous = await fixture.ApiClientAsync(null);

        var touch = await anonymous.GetAsync(Link(html, "apple-touch-icon"), ct);
        Assert.Equal("image/png", touch.Content.Headers.ContentType?.MediaType);

        using var manifest = JsonDocument.Parse(await anonymous.GetStringAsync(Link(html, "manifest"), ct));
        foreach (var icon in manifest.RootElement.GetProperty("icons").EnumerateArray())
        {
            var response = await anonymous.GetAsync(icon.GetProperty("src").GetString(), ct);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        }
    }

    private static string Link(string html, string rel) =>
        Links().Matches(html).Single(m => m.Groups[1].Value == rel).Groups[2].Value;

    [GeneratedRegex("""<link rel="([^"]+)" href="([^"]+)""")]
    private static partial Regex Links();
}
