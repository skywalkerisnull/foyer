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
    /// (<c>Self:FrontUrl</c>, "http://foyer:8080/").
    /// </summary>
    public static Uri FrontAddress(this IConfiguration configuration) => configuration["Self:FrontUrl"] is { Length: > 0 } said ? new(said) : configuration.SelfAddress();

    /// <summary>
    /// For a link that changes something in another part: a client that calls that part's REST API as whoever is asking, so its rules decide.
    /// Write its JSON out in the client; never use the other part's classes. Ask <see cref="IParts"/> first whether the part is there for them, and
    /// save what's this part's own before calling. It gives up after <paramref name="limit"/>. An assistant's call isn't allowed through: it has the other part's own tools.
    /// </summary>
    public static IHttpClientBuilder AddOtherPartClient<TClient>(this IServiceCollection services, IConfiguration configuration, TimeSpan limit) where TClient : class =>
        services.AddHttpClient<TClient>(c => (c.BaseAddress, c.Timeout) = (configuration.FrontAddress(), limit)).AddHttpMessageHandler<AccessTokenHandler>();
}

/// <summary>Calls the API as whoever is asking: the signed-in session's access token, or the one an app sent.</summary>
public sealed class AccessTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (accessor.HttpContext is { } context && await TokenAsync(context) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (context.Items[AssistantCall.Item] is string proof) request.Headers.TryAddWithoutValidation(AssistantCall.Header, proof);
        }

        return await base.SendAsync(request, ct);
    }

    /// <summary>The caller's own token. One that came with the request has already been checked by the time anything asks.</summary>
    public static async Task<string?> TokenAsync(HttpContext context) =>
        AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var sent) && string.Equals(sent.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? sent.Parameter
            : await context.GetTokenAsync(CookieAuthenticationDefaults.AuthenticationScheme, "access_token") is { Length: > 0 } token ? token : null;
}
