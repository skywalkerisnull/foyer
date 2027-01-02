using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foyer.Host.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Connections;

/// <summary>One of a person's calendars, as its service lists it.</summary>
/// <param name="Id">What the service calls it.</param>
/// <param name="Theirs">Whether it can be told it's theirs: of one that can't, nothing is shared until they say.</param>
internal sealed record ListedCalendar(string Id, string Name, bool Main, bool Theirs);

/// <summary>What a service gave for a code or a refresh token.</summary>
internal sealed record Given(string Access, string? Refresh, TimeSpan Lasts, JsonElement Answer);

/// <summary>
/// One person's calendars at a service, read as them. They agree to it there (OAuth 2.0: a code, PKCE and state), apart from signing in to Foyer; what's kept is the refresh token that
/// agreement gave. A service says where to ask, what for, and what its answers mean.
/// </summary>
internal abstract class CalendarLink(IHttpClientFactory clients, ConnectionStore store, AccessTokens tokens, IDataProtectionProvider keys, TimeProvider clock)
{
    /// <summary>More than any calendar has in the months read.</summary>
    private const int MostPages = 28;
    private static readonly TimeSpan Agreeing = TimeSpan.FromMinutes(15);

    private sealed record Handshake(string State, string Verifier, string ReturnTo, Guid Person, Guid Home);

    /// <summary>What it's called in <see cref="ConnectionStore"/>, and in addresses.</summary>
    public abstract string Service { get; }
    /// <summary>For people.</summary>
    public abstract string Name { get; }
    /// <summary>Who's asked: "Microsoft", "Google".</summary>
    protected abstract string Company { get; }
    /// <summary>Whether whoever runs Foyer has set it up, as it is now.</summary>
    public abstract Task<bool> IsOfferedAsync(CancellationToken ct);
    /// <summary>Before the ids of this service's calendars, so two services' never meet. Empty for Microsoft, whose were here first.</summary>
    public virtual string Prefix => "";
    /// <summary>The name its client has among <see cref="IHttpClientFactory"/>'s.</summary>
    protected abstract string ClientName { get; }
    /// <summary>Everything asked with a token is under this.</summary>
    protected abstract Uri Api { get; }
    /// <summary>The least that shows a calendar can be read.</summary>
    protected abstract string Try { get; }

    /// <summary>Where to agree, given what proves the answer is this asking's.</summary>
    protected abstract Task<(string Endpoint, Dictionary<string, string?> Asks)> AuthorizationAsync(CancellationToken ct);
    /// <summary>Where codes and refresh tokens are changed for tokens, with what Foyer proves itself by added to what's asked.</summary>
    protected abstract Task<string> TokenEndpointAsync(Dictionary<string, string> asks, CancellationToken ct);
    /// <summary>What a refused code or refresh token means.</summary>
    protected abstract ConnectionException Refused(JsonElement answer, string grant);
    /// <summary>Who the new connection is to, once it's sure that it may be theirs.</summary>
    protected abstract Task<string> AccountAsync(Given given, Guid person, string subject, CancellationToken ct);
    /// <summary>What an answer that isn't a yes means.</summary>
    protected abstract Task<ConnectionException> WhyAsync(HttpResponseMessage response, bool one, CancellationToken ct);

    public abstract Task<IReadOnlyList<ListedCalendar>> CalendarsAsync(ConnectionEntity connection, CancellationToken ct);
    /// <summary>What's on in one over some days, holding only what its owner shares. What isn't shared isn't asked for.</summary>
    public abstract Task<List<CalendarEventEntity>> EventsAsync(ConnectionEntity connection, CalendarEntity calendar, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    protected ConnectionException NotAsExpected() => new($"{Company} isn't answering as expected.");

    /// <summary>Where to send them to agree, and what to bring back with the answer.</summary>
    public async Task<(string Address, string Handshake)> BeginAsync(Guid person, string returnTo, CancellationToken ct)
    {
        var handshake = new Handshake(Random(), Random(), returnTo, person, CurrentHome.Id);
        var (endpoint, asks) = await AuthorizationAsync(ct);
        foreach (var (name, value) in new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["redirect_uri"] = returnTo, ["state"] = handshake.State,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(handshake.Verifier))), ["code_challenge_method"] = "S256",
        }) asks[name] = value;
        return (QueryHelpers.AddQueryString(endpoint, asks), Handshakes.Protect(JsonSerializer.Serialize(handshake), Agreeing));
        static string Random() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>They agreed, in the browser, as the person and in the home that began it: keep the connection.</summary>
    public async Task FinishAsync(Guid person, string subject, string sealedHandshake, string state, string code, CancellationToken ct)
    {
        Handshake? handshake;
        try
        {
            handshake = JsonSerializer.Deserialize<Handshake>(Handshakes.Unprotect(sealedHandshake));
        }
        catch (CryptographicException)
        {
            handshake = null;
        }

        if (handshake is null || handshake.Person != person || handshake.Home != CurrentHome.Id || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(handshake.State), Encoding.UTF8.GetBytes(state)))
        {
            throw new ConnectionException("That took too long, or was begun somewhere else. Try again.");
        }

        var given = await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = handshake.ReturnTo, ["code_verifier"] = handshake.Verifier }, ct);
        if (given.Refresh is not { } refresh) throw new ConnectionException($"{Company} didn't let Foyer stay connected. Try again.");
        var account = await AccountAsync(given, person, subject, ct);
        await store.SaveAsync(Service, person, account, null, refresh, ct);
    }

    private ITimeLimitedDataProtector Handshakes => keys.CreateProtector($"foyer.{Service}.handshake.v1").ToTimeLimitedDataProtector();

    public async Task CheckAsync(ConnectionEntity connection, CancellationToken ct)
    {
        // What's remembered would say nothing about the connection.
        tokens.Forget(connection.Id);
        using var _ = await UseAsync(connection, Try, ct);
    }

    /// <summary>What's after the service's own address in a link it gave, for <see cref="GetAsync"/>. Null for one that goes anywhere else: a token would go with it.</summary>
    public string? PathOf(string link) => link.StartsWith(Api.AbsoluteUri, StringComparison.Ordinal) && Uri.TryCreate(Api, link[Api.AbsoluteUri.Length..], out var whole) && Api.IsBaseOf(whole) ? link[Api.AbsoluteUri.Length..] : null;

    /// <summary>Asks the service as that person. One they have to connect again is left alone until they do, and one that's been told to wait until then.</summary>
    /// <param name="one">It's one thing among several: that it isn't there or isn't theirs says nothing of the connection.</param>
    public Task<JsonDocument> GetAsync(ConnectionEntity connection, string path, CancellationToken ct, bool one = false) =>
        connection.State == ConnectionEntity.NeedsAgain ? throw new ConnectionException("It needs connecting again.", again: true)
            : tokens.Waits(connection.Id, clock.GetUtcNow()) ? throw new ConnectionException($"{Company} asked Foyer to slow down. It's tried again later.")
            : UseAsync(connection, path, ct, one);

    private Task<JsonDocument> UseAsync(ConnectionEntity connection, string path, CancellationToken ct, bool one = false) => store.UseAsync(connection, async () =>
    {
        try
        {
            return await AskApiAsync(connection, await AccessAsync(connection, ct), path, ct, one);
        }
        catch (ConnectionException ex) when (ex.Again && tokens.Forget(connection.Id))
        {
            // An access token can be refused before its time. A new one says whether the connection still holds.
            return await AskApiAsync(connection, await AccessAsync(connection, ct), path, ct, one);
        }
    });

    private async Task<string> AccessAsync(ConnectionEntity connection, CancellationToken ct)
    {
        if (tokens.Get(connection.Id, clock.GetUtcNow()) is { } kept) return kept;
        var asks = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = store.SecretOf(connection) };
        RefreshAsks(asks);
        var given = await TokenAsync(asks, ct);
        // Where each use gives a new one, the old one runs out.
        if (given.Refresh is { } next) await store.ReplaceSecretAsync(connection.Id, next, CancellationToken.None);
        tokens.Keep(connection.Id, given.Access, clock.GetUtcNow() + given.Lasts - TimeSpan.FromMinutes(5), clock.GetUtcNow());
        return given.Access;
    }

    protected virtual void RefreshAsks(Dictionary<string, string> asks) { }

    private async Task<Given> TokenAsync(Dictionary<string, string> asks, CancellationToken ct)
    {
        var endpoint = await TokenEndpointAsync(asks, ct);
        return await AskAsync(async http =>
        {
            using var response = await http.PostAsync(endpoint, new FormUrlEncodedContent(asks), ct);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!response.IsSuccessStatusCode) throw Refused(answer.RootElement, asks["grant_type"]);
            var root = answer.RootElement.Clone();
            return new Given(root.GetProperty("access_token").GetString()!, root.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null,
                TimeSpan.FromSeconds(root.TryGetProperty("expires_in", out var lasts) && lasts.TryGetInt32(out var seconds) ? seconds : 300), root);
        }, ct);
    }

    /// <summary>One thing, asked with a token that isn't a connection's yet, or one just made.</summary>
    protected Task<JsonDocument> ReadAsync(string access, string path, CancellationToken ct, bool one = false) => AskApiAsync(null, access, path, ct, one);

    private Task<JsonDocument> AskApiAsync(ConnectionEntity? connection, string access, string path, CancellationToken ct, bool one) => AskAsync(async http =>
    {
        var to = new Uri(Api, path);
        // The token goes to the service and nowhere else, whatever a link says.
        if (!Api.IsBaseOf(to)) throw NotAsExpected();
        using var request = new HttpRequestMessage(HttpMethod.Get, to);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        Mark(request);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            if (connection is not null) tokens.Answered(connection.Id);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        }

        var why = await WhyAsync(response, one, ct);
        if (why.Slow && connection is not null) tokens.Slow(connection.Id, clock.GetUtcNow(), response.Headers.RetryAfter?.Delta);
        throw why;
    }, ct);

    protected virtual void Mark(HttpRequestMessage request) { }

    private async Task<T> AskAsync<T>(Func<HttpClient, Task<T>> ask, CancellationToken ct)
    {
        using var http = clients.CreateClient(ClientName);
        try
        {
            return await ask(http);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ConnectionException($"{Company} isn't answering just now.");
        }
    }

    /// <summary>Everything in a list that comes in pages.</summary>
    /// <param name="items">What the list is called in an answer.</param>
    /// <param name="next">The path of the page after an answer, or null at the last.</param>
    protected async Task<List<JsonElement>> AllAsync(ConnectionEntity connection, string path, string items, Func<JsonElement, string?> next, bool one, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        var at = path;
        for (var page = 0; at is not null; page++)
        {
            // Part of a calendar would look like all of it.
            if (page == MostPages) throw new ConnectionException("There's too much in it to read.", onlyThis: true);
            using var answer = await GetAsync(connection, at, ct, one);
            // Not a list: better the copy there is than an empty one.
            if (answer.RootElement.ValueKind != JsonValueKind.Object || !answer.RootElement.TryGetProperty(items, out var there) || there.ValueKind != JsonValueKind.Array) throw NotAsExpected();
            all.AddRange(there.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(i => i.Clone()));
            at = next(answer.RootElement);
        }

        return all;
    }

    protected static bool Is(JsonElement from, string name) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    protected static string? Text(JsonElement from, string name)
    {
        if (from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // Half an emoji: not something that can be read.
            return null;
        }
    }

    /// <summary>To fit, without what the database can't keep, and never half an emoji.</summary>
    internal static string Cut(string text, int most)
    {
        text = text.Replace("\0", "", StringComparison.Ordinal);
        return text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];
    }
}

internal static class CalendarLinks
{
    /// <summary>Those that can be connected.</summary>
    public static async Task<List<CalendarLink>> OfferedAsync(this IEnumerable<CalendarLink> links, CancellationToken ct)
    {
        var offered = new List<CalendarLink>();
        foreach (var link in links)
        {
            if (await link.IsOfferedAsync(ct)) offered.Add(link);
        }

        return offered;
    }
}
