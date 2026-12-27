using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Connections;

/// <summary>
/// One person's Microsoft 365, read through Microsoft Graph as them. They agree to it at Microsoft, apart from signing in to Foyer; what's
/// kept is the refresh token that agreement gave. Foyer proves itself with the same certificate as for sign-in.
/// </summary>
internal sealed class Microsoft365Link(IHttpClientFactory clients, ConnectionStore store, AccessTokens tokens, IOptionsMonitor<OpenIdConnectOptions> signIn, IOptions<FoyerAuthOptions> auth,
    IConfiguration configuration, IDataProtectionProvider keys, TimeProvider clock)
{
    public const string Client = "microsoft-365";

    /// <summary>To read, never to change.</summary>
    public const string Scopes = "offline_access User.Read Calendars.Read";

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
    public async Task FinishAsync(Guid person, string sealedHandshake, string state, string code, CancellationToken ct)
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
        using var me = await GraphAsync(given.Access, "me?$select=displayName,userPrincipalName", ct);
        var account = Text(me, "userPrincipalName") ?? Text(me, "displayName") ?? "Microsoft 365";
        await store.SaveAsync(ConnectionStore.Microsoft365, person, account, null, refresh, ct);
        static string? Text(JsonDocument from, string name) => from.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } said ? said : null;
    }

    public async Task CheckAsync(ConnectionEntity connection, CancellationToken ct)
    {
        // What's remembered would say nothing about the connection.
        tokens.Forget(connection.Id);
        using var _ = await GetAsync(connection, "me/calendars?$select=id&$top=1", ct);
    }

    /// <summary>Asks Graph as that person.</summary>
    public Task<JsonDocument> GetAsync(ConnectionEntity connection, string path, CancellationToken ct) => store.UseAsync(connection, async () => await GraphAsync(await AccessAsync(connection, ct), path, ct));

    private async Task<string> AccessAsync(ConnectionEntity connection, CancellationToken ct)
    {
        if (tokens.Get(connection.Id, clock.GetUtcNow()) is { } kept) return kept;
        var given = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = store.SecretOf(connection), ["scope"] = Scopes }, ct);
        // Each use gives a new one, and the old one runs out.
        if (given.Refresh is { } next) await store.ReplaceSecretAsync(connection.Id, next, CancellationToken.None);
        tokens.Keep(connection.Id, given.Access, clock.GetUtcNow() + given.Lasts - TimeSpan.FromMinutes(5));
        return given.Access;
    }

    private async Task<(string Access, string? Refresh, TimeSpan Lasts)> TokenAsync(Dictionary<string, string> asks, CancellationToken ct)
    {
        var endpoint = (await ProviderAsync(ct)).TokenEndpoint;
        asks["client_id"] = auth.Value.ClientId;
        if (auth.Value.ClientCertificatePath.Length > 0)
        {
            using var certificate = ClientAssertion.Load(auth.Value.ClientCertificatePath, auth.Value.ClientCertificatePassword);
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
                    TimeSpan.FromSeconds(answer.RootElement.TryGetProperty("expires_in", out var lasts) && lasts.TryGetInt32(out var seconds) ? seconds : 300));
            }

            // Taken back, run out, or something they have to do there first (RFC 6749 5.2, OpenID Connect 3.1.2.6).
            var why = answer.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
            throw why is "invalid_grant" or "interaction_required" or "consent_required" or "login_required"
                ? new ConnectionException("Microsoft wants them to agree again.", again: true) : new ConnectionException("Microsoft didn't accept the connection.");
        }, ct);
    }

    private Task<JsonDocument> GraphAsync(string access, string path, CancellationToken ct) => AskAsync(async http =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(configuration["Microsoft365:Graph"] ?? "https://graph.microsoft.com/v1.0/"), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await http.SendAsync(request, ct);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => throw new ConnectionException("Microsoft won't let Foyer see this any more.", again: true),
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
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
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

/// <summary>Access tokens, an hour long at most, in memory only.</summary>
internal sealed class AccessTokens
{
    private readonly ConcurrentDictionary<Guid, (string Token, DateTimeOffset Until)> kept = new();

    public string? Get(Guid connection, DateTimeOffset now) => kept.TryGetValue(connection, out var k) && now < k.Until ? k.Token : null;
    public void Keep(Guid connection, string token, DateTimeOffset until) => kept[connection] = (token, until);
    public void Forget(Guid connection) => kept.TryRemove(connection, out _);
}
