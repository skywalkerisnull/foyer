using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>What spans every part, as data: the web pages show the same (ADR-0002).</summary>
[Authorize(Policy = Policies.Member)]
public sealed class HomeGrpcService(HomeDbContext db, PartsGateway gateway, ClearedAttention cleared) : HomeService.HomeServiceBase
{
    public override async Task<GetMeResponse> GetMe(GetMeRequest request, ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var signIn = PeopleRules.Read(user);
        var person = signIn is null ? null : await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Subject == signIn.Subject, context.CancellationToken);
        return new GetMeResponse { PersonId = person?.Id.ToString() ?? "", Name = person?.Name ?? signIn?.FirstName ?? "", Colour = person?.Colour ?? 1, IsAdult = user.IsAdult() };
    }

    public override async Task<ListAttentionResponse> ListAttention(ListAttentionRequest request, ServerCallContext context)
    {
        var http = context.GetHttpContext();
        // Read before the parts are asked: what's cleared meanwhile is about an answer newer than theirs, so it isn't forgotten below.
        var said = await cleared.OfAsync(http.User, context.CancellationToken);
        var parts = await gateway.AttentionAsync(http.User, context.CancellationToken, request.Parts);
        var (waiting, off, gone) = ClearedAttention.Sort(parts, said, cleared.Oldest);
        // An assistant may be told less than its person, so what's missing from its answer may well still be there.
        if (!http.User.IsAssistant() && !http.Request.Headers.ContainsKey(AssistantCall.Header)) await cleared.ForgetAsync(gone, context.CancellationToken);
        return new ListAttentionResponse { Items = { waiting }, Cleared = { off }, UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) } };
    }

    public override async Task<ClearAttentionResponse> ClearAttention(ClearAttentionRequest request, ServerCallContext context)
    {
        await cleared.ClearAsync(context.GetHttpContext().User, Keys(request.Keys), context.CancellationToken);
        return new();
    }

    public override async Task<PutBackAttentionResponse> PutBackAttention(PutBackAttentionRequest request, ServerCallContext context)
    {
        await cleared.PutBackAsync(context.GetHttpContext().User, Keys(request.Keys), context.CancellationToken);
        return new();
    }

    private static IReadOnlyList<AttentionKey> Keys(IReadOnlyCollection<string> sent)
    {
        if (sent.Count is 0 or > ClearedAttention.MostAtOnce) throw RpcErrors.Invalid("keys", $"Give 1 to {ClearedAttention.MostAtOnce} keys.");
        return [.. sent.Select(k => AttentionKey.Parse(k) ?? throw RpcErrors.Invalid("keys", "Give the keys as ListAttention gave them.")).Distinct()];
    }

    public override async Task<SearchResponse> Search(SearchRequest request, ServerCallContext context)
    {
        var words = request.Q.Trim();
        if (words.Length is 0 or > 100) throw RpcErrors.Invalid("q", words.Length == 0 ? "Enter something to search for." : "Use 100 characters or fewer.");
        var parts = await gateway.SearchAsync(words, context.GetHttpContext().User, context.CancellationToken, request.Parts);
        return new SearchResponse
        {
            Hits = { parts.SelectMany(p => (p.Answer ?? []).Select(h => new Finding { Part = p.Part.Id, Title = h.Title, Detail = h.Detail, Path = h.Path })) },
            UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) },
        };
    }
}
