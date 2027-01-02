using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Prospera.Server.Auth;
using Prospera.Server.Web.Components.Search;

namespace Prospera.Server.Web;

/// <summary>
/// The posts of /search. Neither changes anything: they are posts so that what was typed is in no address, which the reverse
/// proxy logs.
/// </summary>
internal static class SearchEndpoints
{
    public const string Page = "/prospera/search";

    public static void MapSearch(this IEndpointRouteBuilder app)
    {
        // The field at the top of the side rail, and the page's own without a script: the page with the results.
        app.MapForm("/prospera/search/show", Page, (HttpContext _) => FormEndpoints.ShowPage(), changes: false);

        // The results alone, as they are typed. Binding the form is what makes it antiforgery-checked.
        app.MapPost(ProsperaAddress.Within("/prospera/search/results"), async ([FromForm] string? q, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            new RazorComponentResult<SearchResults>(new { View = await SearchView.ForAsync(api, q, context.User.May(ProsperaPolicies.Change), ct), Alone = true })).WithMetadata(new OnlyReadsAttribute("A question, posted so that its words are in no address."));
    }
}
