using System.Net;
using System.Text.Json.Nodes;

namespace Mise.IntegrationTests;

/// <summary>A shop's page shared to the installed app.</summary>
[Collection(MiseCollection.Third)]
public class InstallTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_page_shared_to_the_app_opens_the_product_form_but_only_for_a_parent()
    {
        var manifest = JsonNode.Parse(await (await fixture.ApiClientAsync(null)).GetStringAsync("/manifest.webmanifest", Ct))!;
        var target = manifest["share_target"]!;
        Assert.Equal("GET", (string)target["method"]!);
        var shared = $"{(string)target["action"]!}?{(string)target["params"]!["text"]!}={Uri.EscapeDataString("Cocoa https://www.coles.com.au/product/coles-cocoa-powder-250g-1838060")}";

        var parent = await fixture.PageClientAsync($"Sharer{Guid.NewGuid():N}"[..14]);
        var form = await parent.GetAsync(shared, Ct);
        Assert.StartsWith("/mise/products/new?", form.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var html = await parent.GetStringAsync(form.Headers.Location, Ct);
        Assert.Contains("value=\"Coles cocoa powder 250g\"", html, StringComparison.Ordinal);

        var child = await fixture.PageClientAsync($"child-{Guid.NewGuid():N}"[..14]);
        Assert.DoesNotContain("/mise/products/new", (await child.GetAsync(shared, Ct)).Headers.Location?.OriginalString ?? "", StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await (await fixture.ApiClientAsync(null)).GetAsync(shared, Ct)).StatusCode);
    }
}
