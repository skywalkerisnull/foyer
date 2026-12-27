using System.Net;
using Microsoft.AspNetCore.Http.HttpResults;
using Yarp.ReverseProxy.Forwarder;

namespace Foyer.Host.Parts;

internal static class PartRoutes
{
    /// <summary>The addresses of the parts running here, and what each adds to Home, "Needs a look" and search.</summary>
    public static void MapPartsHere(this WebApplication app, ModuleSet modules)
    {
        foreach (var module in modules.Here)
        {
            var id = module.Info.Id;
            var routes = app.MapGroup("/" + id);
            module.Map(routes);

            routes.MapGet("/", () => Results.LocalRedirect(module.Info.Tabs[0].Path));
            // Asked for by PartsGateway, wherever the front is. No card, nothing waiting and nothing found are all plain empty answers.
            // What is waiting and what is found are part of the API; the card is for the web page only.
            routes.MapGet("/_parts/card", IResult () => module is IHasCard card ? new RazorComponentResult(card.Card) : Results.Content("", "text/html"));
            routes.MapGet("/v1/attention", async (HttpContext http, IEnumerable<IAttention> all, CancellationToken ct) =>
                all.FirstOrDefault(a => a.Module == id) is { } attention ? await attention.GetAsync(http.User, ct) : []);
            routes.MapGet("/v1/search", async (string? q, HttpContext http, IEnumerable<ISearch> all, CancellationToken ct) =>
                all.FirstOrDefault(s => s.Module == id) is { } search && !string.IsNullOrWhiteSpace(q) ? await search.FindAsync(q.Trim(), http.User, ct) : []);
        }
    }

    /// <summary>
    /// The parts in other containers: their requests are passed on as they came. This container has already checked who's asking,
    /// and theirs checks again. An address that doesn't answer comes back as 502 or 504, which the error page explains.
    /// </summary>
    public static void MapPartsElsewhere(this WebApplication app, ModuleSet modules)
    {
        if (modules.Remote.Count == 0) return;
        var client = new HttpMessageInvoker(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(2),
        });
        app.Lifetime.ApplicationStopped.Register(client.Dispose);
        foreach (var (id, address) in modules.Remote)
        {
            var to = address.GetLeftPart(UriPartial.Authority);
            app.MapForwarder($"/{id}/_assets/{{**rest}}", to, ForwarderRequestConfig.Empty, AsItCame.Instance, client).AllowAnonymous();
            app.MapForwarder($"/{id}/{{**rest}}", to, ForwarderRequestConfig.Empty, AsItCame.Instance, client);
        }
    }
}

/// <summary>
/// The request as the browser sent it, to the address it sent it to. What a proxy in front said about the caller has been taken by now
/// (UseForwardedHeaders), and anything left is a claim nobody checked: it's replaced.
/// </summary>
internal sealed class AsItCame : HttpTransformer
{
    public static readonly AsItCame Instance = new();

    public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage request, string destination, CancellationToken ct)
    {
        await base.TransformRequestAsync(context, request, destination, ct);
        var from = context.Request;
        request.Headers.Host = from.Host.Value;
        foreach (var (name, value) in new[] { ("X-Forwarded-For", context.Connection.RemoteIpAddress?.ToString()), ("X-Forwarded-Proto", from.Scheme), ("X-Forwarded-Host", from.Host.Value) })
        {
            request.Headers.Remove(name);
            if (!string.IsNullOrEmpty(value)) request.Headers.TryAddWithoutValidation(name, value);
        }
    }
}
