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

/// <summary>Forwards the signed-in session's access token to the API as a bearer token.</summary>
public sealed class AccessTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (accessor.HttpContext is { } context
            && await context.GetTokenAsync(CookieAuthenticationDefaults.AuthenticationScheme, "access_token") is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await base.SendAsync(request, ct);
    }
}
