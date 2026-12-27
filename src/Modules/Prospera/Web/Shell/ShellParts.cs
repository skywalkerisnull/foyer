using System.Security.Claims;

namespace Prospera.Server.Web.Shell;

/// <summary>What needs a look, in Foyer's list. Foyer asks only for people who may open Prospera; this never answers a child, whatever Settings says.</summary>
internal sealed class ShellAttention(Attention attention) : IAttention
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<Foyer.AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        user.IsAdult() ? [.. (await attention.ListAsync(ct)).Select(i => new Foyer.AttentionItem(i.Title, i.More ?? "", i.Href, i.Action))] : [];
}

/// <summary>The household's own records, from Foyer's search.</summary>
internal sealed class ShellSearch(ProsperaApiClient api) : ISearch
{
    private const int FewOfEach = 4;

    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        user.IsAdult() ? [.. (await SearchView.ForAsync(api, words, ct)).Sections.SelectMany(s => s.Rows.Take(FewOfEach).Select(r => new SearchHit(r.Title, r.What.Length > 0 ? r.What : s.Title, r.Href)))] : [];
}
