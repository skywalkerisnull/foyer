using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer;

public static class ApiClients
{
    /// <summary>Where this container answers itself. Its own pages call its own API there.</summary>
    public static Uri SelfAddress(this IConfiguration configuration) => new(configuration["Self:BaseUrl"] ?? "http://127.0.0.1:8080/");

    public static IHttpClientBuilder AddFoyerApiClient<TClient>(this IServiceCollection services, IConfiguration configuration) where TClient : ApiClient =>
        services.AddHttpClient<TClient>(c => c.BaseAddress = configuration.SelfAddress()).AddHttpMessageHandler<AccessTokenHandler>();

    /// <summary>
    /// Where every part answers, wherever it runs: Foyer's front. That's this container, unless it runs parts by itself; then its settings say
    /// (<c>Self:FrontUrl</c>, "http://foyer:8080/"), and without that it doesn't start: calling itself, it would find no other part and never say why.
    /// </summary>
    public static Uri FrontAddress(this IConfiguration configuration)
    {
        if (!string.IsNullOrWhiteSpace(configuration["Self:FrontUrl"])) return new(configuration["Self:FrontUrl"]!);
        if (configuration["Modules"] is { Length: > 0 } here && !here.Split(',', StringSplitOptions.TrimEntries).Contains("foyer", StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"This container runs {here} without Foyer's front, and part of it calls other parts there. Set Self:FrontUrl to the front's address, such as http://foyer:8080/.");
        }

        return configuration.SelfAddress();
    }

    /// <summary>
    /// For a link that changes something in another part: a client that calls that part's REST API as whoever is asking, so its rules decide.
    /// Write its JSON out in the client; never use the other part's classes. Ask <see cref="IParts"/> first whether the part is there for them, and
    /// save what's this part's own before calling. It gives up after <paramref name="limit"/>. An assistant's call isn't allowed through: it has the other part's own tools.
    /// </summary>
    public static IHttpClientBuilder AddOtherPartClient<TClient>(this IServiceCollection services, IConfiguration configuration, TimeSpan limit) where TClient : class
    {
        var front = configuration.FrontAddress();
        // The person's token is for the front alone: nothing is followed elsewhere, goes through a proxy, or is remembered for the next person.
        return services.AddHttpClient<TClient>(c => (c.BaseAddress, c.Timeout) = (front, limit))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = limit })
            .AddHttpMessageHandler<AccessTokenHandler>();
    }
}

/// <summary>Calls the API for the home it's asked in (<see cref="CurrentHome"/>; without one it doesn't), as whoever is asking: the signed-in session's access token, or the one an app sent.</summary>
public sealed class AccessTokenHandler(IHttpContextAccessor accessor, OwnCall? own = null) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (own is not null) request.Headers.TryAddWithoutValidation(OwnCall.Header, own.Word());
        if (accessor.HttpContext is { } context && await TokenAsync(context) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (context.Items[AssistantCall.Item] is string proof) request.Headers.TryAddWithoutValidation(AssistantCall.Header, proof);
        }

        var response = await base.SendAsync(request, ct);
        if (NotFresh.Read(response) is not { } what) return response;
        response.Dispose();
        throw new ApiNotFreshException(what);
    }

    private static readonly object Already = new();

    /// <summary>For a request made in the image of another: the token that one's caller has, so that it isn't asked for again. Null when they have none.</summary>
    public static void Keep(HttpContext context, string? token) => context.Items[Already] = token;

    /// <summary>The caller's own token. One that came with the request has already been checked by the time anything asks.</summary>
    public static async Task<string?> TokenAsync(HttpContext context) =>
        context.Items.TryGetValue(Already, out var kept) ? (string?)kept
        : AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var sent) && string.Equals(sent.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? sent.Parameter
            : await context.GetTokenAsync(CookieAuthenticationDefaults.AuthenticationScheme, "access_token") is { Length: > 0 } token ? token : null;
}
