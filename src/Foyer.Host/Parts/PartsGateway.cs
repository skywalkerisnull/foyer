using System.Net.Http.Json;
using System.Security.Claims;

namespace Foyer.Host.Parts;

/// <summary>What one part answered. <paramref name="Answer"/> is null when it didn't, or not in time.</summary>
public sealed record FromPart<T>(ModuleInfo Part, T? Answer) where T : class;

/// <summary>
/// Asks every part someone can open for its share of a page: a card, what needs a look, what a search finds. Always over HTTP
/// and with their own session, from this container or another, so the part's own rules decide what they see. All at once, a
/// second at most, and one that fails takes only itself.
/// </summary>
public sealed class PartsGateway(HttpClient http, ModuleSet modules, PartsStore parts, IConfiguration configuration, IHttpContextAccessor accessor, ILogger<PartsGateway> log)
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    public Task<IReadOnlyList<FromPart<string>>> CardsAsync(ClaimsPrincipal user, CancellationToken ct) =>
        AskAsync(user, "card", async (r, c) => await r.Content.ReadAsStringAsync(c), ct);

    public Task<IReadOnlyList<FromPart<List<AttentionItem>>>> AttentionAsync(ClaimsPrincipal user, CancellationToken ct) =>
        AskAsync(user, "attention", (r, c) => r.Content.ReadFromJsonAsync<List<AttentionItem>>(c), ct);

    public Task<IReadOnlyList<FromPart<List<SearchHit>>>> SearchAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        AskAsync(user, "search?q=" + Uri.EscapeDataString(words), (r, c) => r.Content.ReadFromJsonAsync<List<SearchHit>>(c), ct);

    private async Task<IReadOnlyList<FromPart<T>>> AskAsync<T>(ClaimsPrincipal user, string what, Func<HttpResponseMessage, CancellationToken, Task<T?>> read, CancellationToken ct) where T : class
    {
        var asked = new List<Task<FromPart<T>>>();
        foreach (var part in modules.Known.Where(p => modules.IsInstalled(p.Id)))
        {
            switch (await parts.StateAsync(part.Id, user, ct: ct))
            {
                case PartState.Ready: asked.Add(AskOneAsync(part, what, read, ct)); break;
                case PartState.NotAnswering: asked.Add(Task.FromResult(new FromPart<T>(part, null))); break;
            }
        }

        return await Task.WhenAll(asked);
    }

    private async Task<FromPart<T>> AskOneAsync<T>(ModuleInfo part, string what, Func<HttpResponseMessage, CancellationToken, Task<T?>> read, CancellationToken ct) where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try
        {
            // Only ever to the addresses in our own settings: the session goes with it.
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(modules.Remote.GetValueOrDefault(part.Id) ?? configuration.SelfAddress(), $"/{part.Id}/_parts/{what}"));
            if (accessor.HttpContext?.Request.Headers.Cookie.ToString() is { Length: > 0 } session) request.Headers.TryAddWithoutValidation("Cookie", session);
            using var response = await http.SendAsync(request, limit.Token);
            response.EnsureSuccessStatusCode();
            return new FromPart<T>(part, await read(response, limit.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "{Part} didn't answer for {What}.", part.Id, what.Split('?')[0]);
            return new FromPart<T>(part, null);
        }
    }
}
