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
