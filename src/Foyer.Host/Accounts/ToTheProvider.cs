using System.Globalization;
using System.Security.Cryptography;
using Foyer.Host.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Foyer.Host.Accounts;

/// <summary>What every container has to ask Foyer's own provider with (ADR-0029): the rest of Foyer is its client, as it's Entra ID's in a home that uses that.</summary>
internal static class ToTheProvider
{
    public const string Client = "foyer-provider";

    public static IServiceCollection AddOwnProviderClient(this IServiceCollection services, IConfiguration configuration)
    {
        var (at, front) = (AccountsSetup.PublicAddress(configuration), configuration.FrontAddress());
        services.AddSingleton<FoyerItself>();
        services.AddSingleton<OwnProvider>();
        services.AddSingleton<HomeRoles>();
        services.AddHttpClient(Client, c => (c.Timeout, c.MaxResponseContentBufferSize) = (TimeSpan.FromSeconds(10), 1 << 20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
            .AddHttpMessageHandler(sp => new ToFront(at, front, sp.GetRequiredService<OwnCall>())).RemoveAllLoggers();
        return services;
    }

    /// <summary>Many home routers can't send a request back in, so a container may not reach its own public address. What's for it goes to the front directly, and still says the public name.</summary>
    private sealed class ToFront(Uri at, Uri front, OwnCall own) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri is not { IsAbsoluteUri: true } to || to.GetLeftPart(UriPartial.Authority) != at.GetLeftPart(UriPartial.Authority)) throw new InvalidOperationException("Foyer's own provider is at one address, and this isn't it.");
            request.RequestUri = new Uri(front, to.PathAndQuery);
            request.Headers.Host = at.Authority;
            request.Headers.TryAddWithoutValidation(OwnCall.Header, own.Word());
            return base.SendAsync(request, ct);
        }
    }
}

/// <summary>Foyer's proof to its own provider that it's Foyer: made with the keys the containers share, and good for two minutes. So there's no password between them for anyone to set, keep or lose.</summary>
internal sealed class FoyerItself(IDataProtectionProvider keys, TimeProvider clock)
{
    public const string ClientId = "foyer-web";
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(2);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.accounts.foyer-itself.v1");

    public string Word() => protector.Protect(clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

    public bool Is(string? word)
    {
        if (word is not { Length: > 0 and < 500 }) return false;
        try
        {
            return long.TryParse(protector.Unprotect(word), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && (clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() < Lasts;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}

/// <summary>
/// What Foyer's own provider says of itself, above all its keys, as this container last read it. It's read again when it's used and a minute old, so a key that was forgotten is trusted a minute longer at most;
/// and at once for a token that names a key not seen yet. Nothing is asked while nobody is using Foyer.
/// </summary>
internal sealed class OwnProvider(IHttpClientFactory clients, Microsoft.Extensions.Options.IOptions<FoyerAuthOptions> auth, TimeProvider clock, ILogger<OwnProvider> log) : IConfigurationManager<OpenIdConnectConfiguration>, IDisposable
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1), Between = TimeSpan.FromSeconds(1);
    private sealed record Read(OpenIdConnectConfiguration Said, long At);
    private readonly SemaphoreSlim one = new(1);
    private volatile Read? last;
    private long tried = long.MinValue;
    private volatile bool again;

    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        if (last is { } read && !again && clock.GetElapsedTime(read.At) < Fresh) return read.Said;
        return await ReadAsync(cancel);
    }

    /// <summary>A token is about to be checked that may be signed with a key from a moment ago. Anybody can send one that names a key there never was, so it's asked once a second at most.</summary>
    public async Task KnowAsync(string? token, CancellationToken ct)
    {
        if (token is not { Length: > 0 and < 16_000 } || KeyOf(token) is not { } key) return;
        if (last is not { } read || read.Said.SigningKeys.Any(k => k.KeyId == key)) return;
        again = true;
        await ReadAsync(ct);
    }

    private static string? KeyOf(string token)
    {
        try
        {
            return new JsonWebToken(token).Kid is { Length: > 0 and < 100 } key ? key : null;
        }
        catch (ArgumentException)
        {
            // No token at all: whoever checks it says so.
            return null;
        }
    }

    public void RequestRefresh() => again = true;

    private async Task<OpenIdConnectConfiguration> ReadAsync(CancellationToken ct)
    {
        await one.WaitAsync(ct);
        try
        {
            if (last is { } read)
            {
                if (!again && clock.GetElapsedTime(read.At) < Fresh) return read.Said;
                if (Volatile.Read(ref tried) is var at && at != long.MinValue && clock.GetElapsedTime(at) < Between) return read.Said;
            }

            Volatile.Write(ref tried, clock.GetTimestamp());
            try
            {
                using var client = clients.CreateClient(ToTheProvider.Client);
                var said = await OpenIdConnectConfigurationRetriever.GetAsync(auth.Value.Authority + ".well-known/openid-configuration", new HttpDocumentRetriever(client) { RequireHttps = auth.Value.RequireHttpsMetadata }, ct);
                if (said.Issuer != auth.Value.Authority || said.SigningKeys.Count == 0) throw new InvalidOperationException("It isn't this Foyer's.");
                (last, again) = (new(said, clock.GetTimestamp()), false);
                return said;
            }
            catch (Exception e) when (last is not null && !ct.IsCancellationRequested)
            {
                // The front is starting again, say. What it said last still holds: nothing gets in by it that didn't before.
                log.LogWarning("Foyer's own provider didn't answer: {Kind}.", e.GetType().Name);
                return last!.Said;
            }
        }
        finally
        {
            one.Release();
        }
    }

    public void Dispose() => one.Dispose();
}
