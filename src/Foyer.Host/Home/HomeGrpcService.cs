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
public sealed class HomeGrpcService(HomeDbContext db, PartsGateway gateway) : HomeService.HomeServiceBase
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
        var parts = await gateway.AttentionAsync(context.GetHttpContext().User, context.CancellationToken, request.Parts);
        return new ListAttentionResponse
        {
            Items = { parts.SelectMany(p => (p.Answer ?? []).Select(i => new Finding { Part = p.Part.Id, Title = i.Title, Detail = i.Detail, Path = i.Path, Action = i.Action })) },
            UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) },
        };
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
