using Foyer.Tests;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Potager.IntegrationTests;

/// <summary>A form posted from another site of the same domain mustn't work: whatever a page posts to asks for its token.</summary>
public sealed class FormTokenTests(Services services)
{
    [Fact]
    public async Task Whatever_a_page_posts_to_asks_for_its_token()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["mise", "potager", "tablinum", "prospera"], () => [new Mise.Server.MiseModule(), new PotagerModule(), new Tablinum.TablinumModule(), new Prospera.Server.ProsperaModule()], Arrangement.NoRounds);
        var open = foyer.Front.Services.GetServices<EndpointDataSource>().Concat(new[] { "mise", "potager", "tablinum", "prospera" }.SelectMany(p => foyer.Of(p).Services.GetServices<EndpointDataSource>())).SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(m => m is not ("GET" or "HEAD" or "OPTIONS")) == true)
            // The API takes a bearer token, which no other site's page has; it never looks at the cookie.
            .Where(e => e.Metadata.GetMetadata<Grpc.AspNetCore.Server.GrpcMethodMetadata>() is null)
            .Where(e => e.Metadata.GetMetadata<IAntiforgeryMetadata>() is not { RequiresValidation: true })
            // Asked by a program with a token of its own; or JSON, which a form can't send; or checked by hand as the file streams in.
            .Select(e => e.RoutePattern.RawText!).Where(r => !r.StartsWith("/_models/", StringComparison.Ordinal) && !r.Contains("/_parts/", StringComparison.Ordinal) && r is not ("/mcp/" or "/attention/opened" or "/prospera/import/upload"))
            .Distinct().Order().ToList();
        Assert.True(open.Count == 0, string.Join("\n", open));
    }
}
