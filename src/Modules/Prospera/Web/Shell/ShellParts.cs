using System.Security.Claims;
using Prospera.Server.Auth;

namespace Prospera.Server.Web.Shell;

/// <summary>
/// Foyer's own tools for AI assistants search every part and list what needs a look, with the person's ordinary rights. Prospera tells an
/// assistant nothing without everyone's agreement, so it answers only a token of Foyer's own pages, and not one issued to another client.
/// </summary>
internal static class ShellAsker
{
    public static bool MayBeTold(ClaimsPrincipal user, IConfiguration configuration)
    {
        var pages = configuration["Auth:ClientId"] is { Length: > 0 } id ? id : "foyer-web";
        // By the names providers give it. The mock one for development says nothing.
        return user.IsAdult() && user.Claims.Where(c => c.Type is "azp" or "appid" or "client_id").All(c => c.Value == pages);
    }
}

/// <summary>What needs a look, in Foyer's list. Foyer asks only for people who may open Prospera; this never answers a child, whatever Settings says.</summary>
internal sealed class ShellAttention(Attention attention, IConfiguration configuration) : IAttention
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<Foyer.AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        ShellAsker.MayBeTold(user, configuration) ? [.. (await attention.ListAsync(ct)).Select(i => new Foyer.AttentionItem(i.Title, i.More ?? "", i.Href, i.Action))] : [];
}

/// <summary>The household's own records, from Foyer's search.</summary>
internal sealed class ShellSearch(ProsperaApiClient api, IConfiguration configuration) : ISearch
{
    private const int FewOfEach = 4;

    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        ShellAsker.MayBeTold(user, configuration) ? [.. (await SearchView.ForAsync(api, words, user.May(ProsperaPolicies.Change), ct)).Sections.SelectMany(s => s.Rows.Take(FewOfEach).Select(r => new SearchHit(r.Title, r.What.Length > 0 ? r.What : s.Title, r.Href)))] : [];
}
