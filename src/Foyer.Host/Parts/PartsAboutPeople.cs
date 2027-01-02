using System.Text.Json;

namespace Foyer.Host.Parts;

/// <summary>What a part said. <paramref name="Answer"/> is null when it couldn't be reached, or not in time.</summary>
internal sealed record PartSaid<T>(ModuleInfo Part, T? Answer) where T : class;

internal sealed record Yes(bool Is);

/// <summary>
/// Asks every installed part about people (<see cref="IAboutPeople"/>), one turned off in Settings too, as what it has is still there: one running here by its service, one elsewhere at an address of its container
/// that only the front can use. Unlike <see cref="PartsGateway"/>, it isn't as the person asking, who may not be able to open the part.
/// </summary>
internal sealed partial class PartsAboutPeople(IHttpClientFactory clients, IServiceScopeFactory scopes, ModuleSet modules, FrontProof proof, OwnCall own, ILogger<PartsAboutPeople> log)
{
    public const string Client = "about-people";
    public const string Door = "/_about-people/";
    private static readonly TimeSpan ToAnswer = TimeSpan.FromSeconds(5);
    /// <summary>With the person held still for it, so not for long.</summary>
    private static readonly TimeSpan ToAnswerAgain = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ToMove = TimeSpan.FromSeconds(30);

    internal enum What { Holds = 1, Unlinked, Link, MayMove, Move, PointsAt }

    internal sealed record Question(What What, Guid? Person = null, Guid? To = null, string? Id = null);

    public Task<IReadOnlyList<PartSaid<Yes>>> HoldsAsync(Guid person, CancellationToken ct) => AskAllAsync<Yes>(new(What.Holds, person), ToAnswer, ct);

    /// <summary>Just before someone goes.</summary>
    public Task<IReadOnlyList<PartSaid<Yes>>> StillHoldsAsync(Guid person, CancellationToken ct) => AskAllAsync<Yes>(new(What.Holds, person), ToAnswerAgain, ct);

    public Task<IReadOnlyList<PartSaid<Yes>>> StillPointsAtAsync(Guid person, CancellationToken ct) => AskAllAsync<Yes>(new(What.PointsAt, person), ToAnswerAgain, ct);

    public Task<IReadOnlyList<PartSaid<Yes>>> MayMoveAsync(Guid from, Guid to, CancellationToken ct) => AskAllAsync<Yes>(new(What.MayMove, from, to), ToAnswer, ct);

    public Task<PartSaid<List<PartPerson>>> UnlinkedAsync(ModuleInfo part, CancellationToken ct) => AskAsync<List<PartPerson>>(part, new(What.Unlinked), ToAnswer, ct);

    public Task<PartSaid<Yes>> LinkAsync(ModuleInfo part, string id, Guid person, CancellationToken ct) => AskAsync<Yes>(part, new(What.Link, person, Id: id), ToAnswer, ct);

    public Task<PartSaid<Yes>> MoveAsync(ModuleInfo part, Guid from, Guid to, CancellationToken ct) => AskAsync<Yes>(part, new(What.Move, from, to), ToMove, ct);

    public IReadOnlyList<ModuleInfo> Installed => [.. modules.Known.Where(m => modules.IsInstalled(m.Id))];

    private async Task<IReadOnlyList<PartSaid<T>>> AskAllAsync<T>(Question question, TimeSpan within, CancellationToken ct) where T : class =>
        await Task.WhenAll(Installed.Select(p => AskAsync<T>(p, question, within, ct)));

    private async Task<PartSaid<T>> AskAsync<T>(ModuleInfo part, Question question, TimeSpan within, CancellationToken ct) where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(within);
        try
        {
            if (!modules.Remote.TryGetValue(part.Id, out var address))
            {
                await using var scope = scopes.CreateAsyncScope();
                return new(part, (T)await AnswerAsync(scope.ServiceProvider, part.Id, question, limit.Token));
            }

            var (path, body) = (Door + part.Id, JsonSerializer.SerializeToUtf8Bytes(question));
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, path)) { Content = new ByteArrayContent(body) };
            request.Headers.Add(FrontProof.Header, proof.Make(path, body));
            request.Headers.Add(OwnCall.Header, own.Word());
            using var response = await clients.CreateClient(Client).SendAsync(request, limit.Token);
            response.EnsureSuccessStatusCode();
            return new(part, Read<T>(await response.Content.ReadAsStringAsync(limit.Token)));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Which part and what kind of question, never who.
            DidntAnswer(log, ex, part.Id, question.What);
            return new(part, null);
        }
    }

    // Everything must be there: one that says something else, as another version might, hasn't answered.
    private static readonly JsonSerializerOptions AsAsked = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true };

    /// <summary>Null when it isn't an answer to what was asked.</summary>
    internal static T? Read<T>(string body) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, AsAsked);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<object> AnswerAsync(IServiceProvider services, string part, Question q, CancellationToken ct)
    {
        var about = services.GetServices<IAboutPeople>().FirstOrDefault(a => a.Module == part);
        // One that knows nobody: nothing of theirs to keep, link or move.
        if (about is null) return q.What == What.Unlinked ? new List<PartPerson>() : new Yes(q.What is What.MayMove or What.Move);
        switch (q)
        {
            case { What: What.Holds, Person: { } person }: return new Yes(await about.HoldsAsync(person, ct));
            case { What: What.PointsAt, Person: { } person }: return new Yes(await about.PointsAtAsync(person, ct));
            case { What: What.Unlinked }: return (await about.UnlinkedAsync(ct)).ToList();
            case { What: What.Link, Person: { } person, Id: { } id }: return new Yes(await about.LinkAsync(id, person, ct));
            case { What: What.MayMove, Person: { } from, To: { } to }: return new Yes(await about.MayMoveAsync(from, to, ct));
            case { What: What.Move, Person: { } from, To: { } to } when from != to:
                await about.MoveAsync(from, to, ct);
                return new Yes(true);
            default: throw new InvalidOperationException("That isn't a question about people.");
        }
    }

    /// <summary>
    /// Where a part's own container is asked. A container's address isn't a secret, so without a proof only the front can make it's an address there isn't,
    /// whoever is signed in. The front has none, and passes on nothing sent to it: only addresses that begin with a part's name go to its container.
    /// </summary>
    public static void MapDoor(WebApplication app, ModuleSet modules)
    {
        if (modules.IsFront) return;
        foreach (var id in modules.Here.Select(m => m.Info.Id))
        {
            app.MapPost(Door + id, async (HttpContext http, FrontProof proof, CancellationToken ct) =>
            {
                if (http.Request.Headers[FrontProof.Header] is not [{ } header] || !proof.IsOne(header) || http.Request.ContentLength is not (> 0 and <= 4096 and var length)) return Results.NotFound();
                var body = new byte[(int)length];
                await http.Request.Body.ReadExactlyAsync(body, ct);
                if (!await proof.TakeAsync(header, http.Request.Path, body, ct) || JsonSerializer.Deserialize<Question>(body) is not { } question) return Results.NotFound();
                return Results.Json(await AnswerAsync(http.RequestServices, id, question, ct));
            }).AllowAnonymous().DisableAntiforgery().WithMetadata(new OnlyReadsAttribute("Asked by the front alone, which has refused already what it would refuse."));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Part} didn't answer about people ({What})")]
    private static partial void DidntAnswer(ILogger log, Exception ex, string part, What what);
}
