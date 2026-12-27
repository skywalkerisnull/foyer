using System.Security.Claims;
using Prospera.Server.Auth;

namespace Prospera.Server.Web.Shell;

/// <summary>
/// Whom Prospera answers when Foyer asks every part. Never a child, whatever Settings says, and never an assistant: what is found has single transactions and
/// shares in it, which people were told aren't sent. So neither class has an <see cref="RpcAttribute"/>.
/// </summary>
internal static class ShellAsker
{
    public static bool MayBeTold(ClaimsPrincipal? user) => user is not null && user.IsAdult() && !user.IsAssistant();
}

/// <summary>What needs a look, in Foyer's list.</summary>
internal sealed class ShellAttention(Attention attention) : IAttention
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<Foyer.AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        ShellAsker.MayBeTold(user) ? [.. (await attention.ListAsync(ct)).Select(i => new Foyer.AttentionItem(i.Title, i.More ?? "", i.Href, i.Action))] : [];
}

/// <summary>The household's own records, from Foyer's search.</summary>
internal sealed class ShellSearch(ProsperaApiClient api) : ISearch
{
    private const int FewOfEach = 4;

    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        ShellAsker.MayBeTold(user)
            ? [.. (await SearchView.ForAsync(api, words, user.May(ProsperaPolicies.Change), ct)).Sections.SelectMany(s => s.Rows.Take(FewOfEach).Select(r => new SearchHit(r.Title, r.What.Length > 0 ? r.What : s.Title, r.Href)))]
            : [];
}
