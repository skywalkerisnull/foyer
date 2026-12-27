using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Foyer.Host.Connections;

/// <summary>
/// One person's Microsoft 365, read through Microsoft Graph as them. They agree to it at Microsoft, apart from signing in to Foyer; what's
/// kept is the refresh token that agreement gave. Foyer proves itself with the same certificate as for sign-in.
/// </summary>
internal sealed class Microsoft365Link(IHttpClientFactory clients, ConnectionStore store, AccessTokens tokens, IOptionsMonitor<OpenIdConnectOptions> signIn, IOptions<FoyerAuthOptions> auth,
    IConfiguration configuration, IDataProtectionProvider keys, TimeProvider clock, ILogger<Microsoft365Link> log)
{
    public const string Client = "microsoft-365";

    /// <summary>To read, never to change.</summary>
    public const string Scopes = "openid offline_access User.Read Calendars.Read";

    private const string Try = "me/calendars?$select=id&$top=1";
    /// <summary>AADSTS9002327: a token for a single-page application is given only to a browser.</summary>
    private const int ForPagesOnly = 9002327;
    private static readonly HashSet<string?> Known = ["invalid_request", "invalid_client", "invalid_grant", "invalid_scope", "unauthorized_client", "unsupported_grant_type", "interaction_required", "consent_required", "login_required", "temporarily_unavailable", "server_error"];
    private static readonly TimeSpan Agreeing = TimeSpan.FromMinutes(15);
    private readonly ITimeLimitedDataProtector handshakes = keys.CreateProtector("foyer.microsoft-365.handshake.v1").ToTimeLimitedDataProtector();

    private sealed record Handshake(string State, string Verifier, string ReturnTo, Guid Person);

    /// <summary>Only where people sign in with Microsoft: it's the same registration.</summary>
    public bool IsOffered => configuration.GetValue<bool?>("Microsoft365:Offered") ?? (Uri.TryCreate(auth.Value.Authority, UriKind.Absolute, out var at) && at.Host == "login.microsoftonline.com");

    /// <summary>Where to send them to agree, and what to bring back with the answer.</summary>
    public async Task<(string Address, string Handshake)> BeginAsync(Guid person, string returnTo, CancellationToken ct)
    {
        var handshake = new Handshake(Random(), Random(), returnTo, person);
        var address = QueryHelpers.AddQueryString((await ProviderAsync(ct)).AuthorizationEndpoint, new Dictionary<string, string?>
        {
            ["client_id"] = auth.Value.ClientId, ["response_type"] = "code", ["response_mode"] = "query", ["redirect_uri"] = returnTo, ["scope"] = Scopes, ["state"] = handshake.State,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(handshake.Verifier))), ["code_challenge_method"] = "S256", ["prompt"] = "select_account",
        });
        return (address, handshakes.Protect(JsonSerializer.Serialize(handshake), Agreeing));
        static string Random() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>They agreed, in the browser and as the person that began it: keep the connection.</summary>
    public async Task FinishAsync(Guid person, string subject, string sealedHandshake, string state, string code, CancellationToken ct)
    {
        Handshake? handshake;
        try
        {
            handshake = JsonSerializer.Deserialize<Handshake>(handshakes.Unprotect(sealedHandshake));
        }
        catch (CryptographicException)
        {
            handshake = null;
        }

        if (handshake is null || handshake.Person != person || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(handshake.State), Encoding.UTF8.GetBytes(state)))
        {
            throw new ConnectionException("That took too long, or was begun somewhere else. Try again.");
        }

        var given = await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = handshake.ReturnTo, ["code_verifier"] = handshake.Verifier }, ct);
        if (given.Refresh is not { } refresh) throw new ConnectionException("Microsoft didn't let Foyer stay connected. Try again.");
        // On a shared tablet Microsoft offers whoever has signed in there. A calendar is connected by its owner and no one else.
        if (given.Subject != subject) throw new ConnectionException("That's another account. Choose the one you sign in to Foyer with.");
        using var me = await GraphAsync(given.Access, "me?$select=displayName,userPrincipalName", ct);
        try
        {
            using var _ = await GraphAsync(given.Access, Try, ct);
        }
        catch (ConnectionException)
        {
            throw new ConnectionException("Foyer couldn't read a calendar in that account.");
        }

        var account = Text(me, "userPrincipalName") ?? Text(me, "displayName") ?? "Microsoft 365";
        await store.SaveAsync(ConnectionStore.Microsoft365, person, account, null, refresh, ct);
        static string? Text(JsonDocument from, string name) => from.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } said ? said : null;
    }

    public async Task CheckAsync(ConnectionEntity connection, CancellationToken ct)
    {
        // What's remembered would say nothing about the connection.
        tokens.Forget(connection.Id);
        using var _ = await UseAsync(connection, Try, ct);
    }

    private Uri Graph => new(configuration["Microsoft365:Graph"] ?? "https://graph.microsoft.com/v1.0/");

    /// <summary>What's after Graph's own address in a link it gave, for <see cref="GetAsync"/>. Null for one that goes anywhere else: a token would go with it.</summary>
    public string? PathOf(string link) => link.StartsWith(Graph.AbsoluteUri, StringComparison.Ordinal) && Uri.TryCreate(Graph, link[Graph.AbsoluteUri.Length..], out var whole) && Graph.IsBaseOf(whole) ? link[Graph.AbsoluteUri.Length..] : null;

    /// <summary>Asks Graph as that person. One they have to connect again is left alone until they do.</summary>
    /// <param name="one">It's one thing among several: that it isn't there or isn't theirs says nothing of the connection.</param>
    public Task<JsonDocument> GetAsync(ConnectionEntity connection, string path, CancellationToken ct, bool one = false) =>
        connection.State == ConnectionEntity.NeedsAgain ? throw new ConnectionException("It needs connecting again.", again: true) : UseAsync(connection, path, ct, one);

    private Task<JsonDocument> UseAsync(ConnectionEntity connection, string path, CancellationToken ct, bool one = false) => store.UseAsync(connection, async () =>
    {
        try
        {
            return await GraphAsync(await AccessAsync(connection, ct), path, ct, one);
        }
        catch (ConnectionException ex) when (ex.Again && tokens.Forget(connection.Id))
        {
            // An access token can be refused before its time. A new one says whether the connection still holds.
            return await GraphAsync(await AccessAsync(connection, ct), path, ct, one);
        }
    });

    private async Task<string> AccessAsync(ConnectionEntity connection, CancellationToken ct)
    {
        if (tokens.Get(connection.Id, clock.GetUtcNow()) is { } kept) return kept;
        var given = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = store.SecretOf(connection), ["scope"] = Scopes }, ct);
        // Each use gives a new one, and the old one runs out.
        if (given.Refresh is { } next) await store.ReplaceSecretAsync(connection.Id, next, CancellationToken.None);
        tokens.Keep(connection.Id, given.Access, clock.GetUtcNow() + given.Lasts - TimeSpan.FromMinutes(5), clock.GetUtcNow());
        return given.Access;
    }

    private async Task<(string Access, string? Refresh, TimeSpan Lasts, string? Subject)> TokenAsync(Dictionary<string, string> asks, CancellationToken ct)
    {
        var endpoint = (await ProviderAsync(ct)).TokenEndpoint;
        asks["client_id"] = auth.Value.ClientId;
        if (tokens.Certificate is { } certificate)
        {
            asks["client_assertion_type"] = ClientAssertion.Type;
            asks["client_assertion"] = ClientAssertion.Create(certificate, auth.Value.ClientId, endpoint, clock.GetUtcNow());
        }
        else if (auth.Value.ClientSecret.Length > 0)
        {
            asks["client_secret"] = auth.Value.ClientSecret;
        }

        return await AskAsync(async http =>
        {
            using var response = await http.PostAsync(endpoint, new FormUrlEncodedContent(asks), ct);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (response.IsSuccessStatusCode)
            {
                return (answer.RootElement.GetProperty("access_token").GetString()!, answer.RootElement.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null,
                    TimeSpan.FromSeconds(answer.RootElement.TryGetProperty("expires_in", out var lasts) && lasts.TryGetInt32(out var seconds) ? seconds : 300),
                    // Straight from Microsoft over https, so its signature needn't be checked (OpenID Connect 3.1.3.7).
                    answer.RootElement.TryGetProperty("id_token", out var id) && id.GetString() is { } who ? new JsonWebToken(who).Subject : null);
            }

            // Taken back, run out, or something they have to do there first (RFC 6749 5.2, OpenID Connect 3.1.2.6).
            var why = answer.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
            // Only the number, never the sentence that comes with it, which can name an account.
            var number = answer.RootElement.TryGetProperty("error_codes", out var codes) && codes.ValueKind == JsonValueKind.Array && codes.GetArrayLength() > 0 && codes[0].ValueKind == JsonValueKind.Number && codes[0].TryGetInt32(out var first) ? first : 0;
            log.LogWarning("Microsoft refused a {Grant}: {Error}, AADSTS{Number}.", asks["grant_type"], Known.Contains(why) ? why : "another error", number);
            var code = number > 0 ? $" Its code is AADSTS{number}." : "";
            throw why is "invalid_grant" or "interaction_required" or "consent_required" or "login_required" ? new ConnectionException("Microsoft wants you to agree again." + code, again: true)
                : number == ForPagesOnly ? new ConnectionException("In Entra, Foyer's address for this is listed under \"Single-page application\". Remove it there and add it under \"Web\"." + code)
                : new ConnectionException("Microsoft didn't accept the connection." + code);
        }, ct);
    }

    private Task<JsonDocument> GraphAsync(string access, string path, CancellationToken ct, bool one = false) => AskAsync(async http =>
    {
        var to = new Uri(Graph, path);
        // The token goes to Graph and nowhere else, whatever a link says.
        if (!Graph.IsBaseOf(to)) throw new ConnectionException("Microsoft isn't answering as expected.");
        using var request = new HttpRequestMessage(HttpMethod.Get, to);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await http.SendAsync(request, ct);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)),
            HttpStatusCode.Unauthorized => throw new ConnectionException("Microsoft won't let Foyer see this any more.", again: true),
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound when one => throw new ConnectionException("Microsoft no longer has it.", onlyThis: true),
            _ => throw new ConnectionException("Microsoft isn't answering as expected."),
        };
    }, ct);

    private async Task<T> AskAsync<T>(Func<HttpClient, Task<T>> ask, CancellationToken ct)
    {
        using var http = clients.CreateClient(Client);
        try
        {
            return await ask(http);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ConnectionException("Microsoft isn't answering just now.");
        }
    }

    private async Task<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration> ProviderAsync(CancellationToken ct)
    {
        try
        {
            return await signIn.Get(OpenIdConnectDefaults.AuthenticationScheme).ConfigurationManager!.GetConfigurationAsync(ct);
        }
        catch (InvalidOperationException)
        {
            throw new ConnectionException("Microsoft isn't answering just now.");
        }
    }
}

/// <summary>Access tokens, an hour long at most, in memory only; and what Foyer asks for them with.</summary>
internal sealed class AccessTokens(IOptions<FoyerAuthOptions> auth)
{
    private readonly Lazy<X509Certificate2?> certificate = new(() => auth.Value.ClientCertificatePath is { Length: > 0 } path ? ClientAssertion.Load(path, auth.Value.ClientCertificatePassword) : null);

    /// <summary>Read once and never let go: what signs with it is remembered by its thumbprint, and shared with signing in.</summary>
    public X509Certificate2? Certificate => certificate.Value;

    private readonly ConcurrentDictionary<Guid, (string Token, DateTimeOffset Until)> kept = new();

    public string? Get(Guid connection, DateTimeOffset now) => kept.TryGetValue(connection, out var k) && now < k.Until ? k.Token : null;
    public void Keep(Guid connection, string token, DateTimeOffset until, DateTimeOffset now)
    {
        foreach (var (over, k) in kept) if (k.Until < now) kept.TryRemove(over, out _);
        kept[connection] = (token, until);
    }

    /// <summary>Whether there was one.</summary>
    public bool Forget(Guid connection) => kept.TryRemove(connection, out _);
}
