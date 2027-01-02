using Foyer.Contracts.Home.V1;
using Foyer.Host.Assistants;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>What spans every part, as data: the web pages show the same (ADR-0002).</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class HomeGrpcService(HomeDbContext db, PartsGateway gateway, AssistantStore assistants, ClearedAttention cleared, Notices notices, SettingsReader settings, IZones zones, TimeProvider clock) : HomeService.HomeServiceBase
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
        var (me, assistant) = (await assistants.PersonAsync(http.User, context.CancellationToken), ByAssistant(http));
        // Read before the parts are asked: what's cleared meanwhile is about an answer newer than theirs, so it isn't forgotten below.
        var said = await cleared.OfAsync(me, context.CancellationToken);
        var parts = await gateway.AttentionAsync(http.User, context.CancellationToken, request.Parts);
        // A part may tell an assistant less than its person, and what it told the person has passed that already. So an assistant gets only what's waiting.
        var told = assistant || me is not { } person ? [] : await notices.OfAsync(person, http.User, request.Parts, context.CancellationToken);
        // Foyer's own is about what's theirs alone, so an assistant isn't told of it either.
        if (!assistant && me is { } own && (request.Parts.Count == 0 || request.Parts.Contains(ModuleSet.Home)))
        {
            var ours = await Lumen.LumenKeeping.TellAsync(db, settings, own, clock.GetUtcNow(), await zones.OfAsync(http.User, context.CancellationToken), context.CancellationToken);
            parts = [new(ShellData.HomeArea, ours is null ? [] : [ours]), .. parts];
        }

        var (waiting, off, gone) = ClearedAttention.Sort(parts, told, said, cleared.Oldest);
        // An assistant may be told less than its person, so what's missing from its answer may well still be there.
        if (!assistant) await cleared.ForgetAsync(gone, context.CancellationToken);
        return new ListAttentionResponse { Items = { waiting }, Cleared = { off }, UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) } };
    }

    public override async Task<ClearAttentionResponse> ClearAttention(ClearAttentionRequest request, ServerCallContext context)
    {
        var http = context.GetHttpContext();
        await cleared.ClearAsync(http.User, Keys(request.Keys), ByAssistant(http) ? null : request.All ? Did.ClearedWithAll : Did.Cleared, context.CancellationToken);
        return new();
    }

    public override async Task<PutBackAttentionResponse> PutBackAttention(PutBackAttentionRequest request, ServerCallContext context)
    {
        var http = context.GetHttpContext();
        await cleared.PutBackAsync(http.User, Keys(request.Keys), ByAssistant(http) ? null : Did.PutBack, context.CancellationToken);
        return new();
    }

    public override async Task<OpenAttentionResponse> OpenAttention(OpenAttentionRequest request, ServerCallContext context)
    {
        var http = context.GetHttpContext();
        var key = Keys([request.Key])[0];
        var path = ByAssistant(http) || await assistants.PersonAsync(http.User, context.CancellationToken) is not { } me ? null : await notices.OpenAsync(me, http.User, key, context.CancellationToken);
        return new() { Path = path ?? "" };
    }

    /// <summary>Someone's assistant, or Lumen for them.</summary>
    private static bool ByAssistant(HttpContext http) => http.User.IsAssistant() || http.Request.Headers.ContainsKey(AssistantCall.Header);

    private static IReadOnlyList<AttentionKey> Keys(IReadOnlyCollection<string> sent)
    {
        if (sent.Count is 0 or > ClearedAttention.MostAtOnce) throw RpcErrors.Invalid("keys", $"Give 1 to {ClearedAttention.MostAtOnce} keys.");
        return [.. sent.Select(k => AttentionKey.Parse(k) ?? throw RpcErrors.Invalid("keys", "Give the keys as ListAttention gave them.")).Distinct()];
    }

    [OnlyReads("A question, posted so that its words are in no address.")]
    public override async Task<SearchResponse> Search(SearchRequest request, ServerCallContext context)
    {
        var words = request.Q.Trim();
        if (settings.Get(ServerSettings.SearchLongest) is var longest && (words.Length == 0 || words.Length > longest)) throw RpcErrors.Invalid("q", words.Length == 0 ? "Enter something to search for." : $"Use {longest} characters or fewer.");
        var parts = await gateway.SearchAsync(words, context.GetHttpContext().User, context.CancellationToken, request.Parts);
        return new SearchResponse
        {
            Hits = { parts.SelectMany(p => (p.Answer ?? []).Select(h => new Finding { Part = p.Part.Id, Title = h.Title, Detail = h.Detail, Path = h.Path })) },
            UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) },
        };
    }
}
