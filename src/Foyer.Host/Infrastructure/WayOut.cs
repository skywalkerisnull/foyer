using System.Diagnostics;
using System.Net;
using System.Net.Http.Metrics;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Microsoft.Extensions.Http;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// The one way out of Foyer (docs/design/homes-apart.md, "Everything that goes out"). Every call to anywhere over HTTP goes through it, last of all before it's sent. It's made for a home
/// (<see cref="CurrentHome"/>), or is the installation's own and says why (<see cref="InstallationsOwn"/>); anything else isn't sent. What says which home it is, or proves that one of our containers is asking,
/// goes to our own containers and never to anybody else.
/// </summary>
/// <param name="client">What calls, for a trace and for whoever has to find a call without a home.</param>
/// <param name="ours">Whether an address is one of our own containers'.</param>
/// <param name="installations">Why every call of this client is the installation's own. Null when each says.</param>
internal sealed partial class WayOut(string client, Func<Uri, bool> ours, ILogger? log = null, string? installations = null) : DelegatingHandler
{
    /// <summary>For a library that's given its handler, and calls nobody of ours.</summary>
    public static WayOut Of(string client, HttpMessageHandler inner, ILogger? log = null, string? installations = null)
    {
        EveryWayOut.WithoutCookies(inner);
        return new(client, _ => false, log, installations) { InnerHandler = inner };
    }

    private static readonly string[] Proofs = [OwnCall.Header, FrontProof.Header, ModelProof.Header, AssistantCall.Header];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Before(request);
        return base.SendAsync(request, cancellationToken);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Before(request);
        return base.Send(request, cancellationToken);
    }

    private void Before(HttpRequestMessage request)
    {
        var home = Home(client, log, installations);
        if (request.RequestUri is { } to && !ours(to) && Names(request, home) is { } what)
        {
            if (log is not null) Told(log, client, what);
            throw new InvalidOperationException($"{client} was about to send {what} out of Foyer.");
        }

        if (home is { } its) HttpMetricsEnrichmentContext.AddCallback(request, c => c.AddCustomTag(Telemetry.HomeTag, its.ToString()));
    }

    /// <summary>The home a call is for, or null when it's the installation's own. For what has no handler, such as a socket.</summary>
    public static Guid? Home(string client, ILogger? log = null, string? installations = null)
    {
        if (CurrentHome.IdOrNone is { } home) return home;
        if ((installations ?? InstallationsOwn.Reason) is not null) return null;
        // Some callers take any failure for a service that's away, so it's said here too.
        if (log is not null) NoHome(log, client);
        throw new InvalidOperationException($"{client} was asked to call out of Foyer for no home. Say which with CurrentHome.Be, or that it's the installation's own with InstallationsOwn.Call.");
    }

    private static string? Names(HttpRequestMessage request, Guid? home)
    {
        if (Proofs.FirstOrDefault(request.Headers.Contains) is { } proof) return proof;
        if (home is not { } its) return null;
        string[] ways = [its.ToString("D"), its.ToString("N")];
        bool Has(string text) => ways.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has(request.RequestUri!.OriginalString) || request.Headers.Any(h => h.Value.Any(Has)) || request.Content?.Headers.Any(h => h.Value.Any(Has)) == true ? "a home's id" : null;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Client} was asked to call out of Foyer for no home, so it didn't")]
    private static partial void NoHome(ILogger log, string client);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Client} was about to send {What} out of Foyer, so it didn't")]
    private static partial void Told(ILogger log, string client, string what);
}

/// <summary>Puts <see cref="WayOut"/> round every client a part or the shell asks for, whoever registered it, and lets none of them keep cookies: a handler is shared by everyone who asks within two minutes.</summary>
internal sealed class EveryWayOut(IConfiguration configuration, ModuleSet modules, ILoggerFactory logs, FetchedToday fetched) : IHttpMessageHandlerBuilderFilter
{
    private readonly ILogger log = logs.CreateLogger<WayOut>();

    /// <summary>Counted otherwise, or not fetched at all: our own containers, the models' gateway, and what's sent to phones. Whatever isn't named here is counted.</summary>
    private static readonly HashSet<string> NotFetched = [PartsAboutPeople.Client, nameof(PartsGateway), ModelsAtFront.Client, Lumen.Gateway.Client, nameof(Notifications.IPushTransport)];

    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        if (WithoutCookies(builder.PrimaryHandler)) builder.AdditionalHandlers.Add(new OwnCookies());
        // Each time it goes out, a redirect too. Which of ours it is shows only by its address, as parts name their own clients.
        if (!NotFetched.Contains(builder.Name ?? "")) builder.AdditionalHandlers.Add(new CountsFetches(fetched, IsOurs));
        // Last, so that it sees what the others have put on.
        builder.AdditionalHandlers.Add(new WayOut(builder.Name is { Length: > 0 } name ? name : "A client without a name", IsOurs, log));
    };

    /// <summary>Foyer calling itself or a part, by the addresses the server's files give.</summary>
    public bool IsOurs(Uri to) => modules.Remote.Values.Append(configuration.SelfAddress()).Append(configuration.FrontAddress()).Any(a => Uri.Compare(a, to, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0);

    /// <summary>True when it kept cookies and followed redirects, which some sites only answer to together: <see cref="OwnCookies"/> then does both, for one call.</summary>
    internal static bool WithoutCookies(HttpMessageHandler handler)
    {
        switch (handler)
        {
            case SocketsHttpHandler { UseCookies: true } s:
                var both = s.AllowAutoRedirect;
                (s.UseCookies, s.AllowAutoRedirect) = (false, false);
                return both;
            case HttpClientHandler { UseCookies: true } h:
                var two = h.AllowAutoRedirect;
                (h.UseCookies, h.AllowAutoRedirect) = (false, false);
                return two;
            default:
                return false;
        }
    }
}

/// <summary>
/// Follows a redirect as .NET does, and brings the cookies the site gave on the way, for this one call. A site that sets one and sends the browser back to the same page still answers, and nobody's cookie
/// is there for the next to ask.
/// </summary>
internal sealed class OwnCookies : DelegatingHandler
{
    private const int Most = 5;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var cookies = new CookieContainer();
        for (var followed = 0; ; followed++)
        {
            var at = request.RequestUri!;
            var response = await base.SendAsync(request, cancellationToken);
            Keep(cookies, at, response);
            if (followed == Most || Next(response, at) is not { } next) return response;
            response.Dispose();
            // As browsers do, and .NET: what was posted isn't posted again, but for a 307 or a 308.
            if (response.StatusCode == HttpStatusCode.SeeOther ? request.Method != HttpMethod.Get && request.Method != HttpMethod.Head : (int)response.StatusCode < 303 && request.Method == HttpMethod.Post)
                (request.Method, request.Content, request.Headers.TransferEncodingChunked) = (HttpMethod.Get, null, null);
            request.Headers.Authorization = null;
            request.RequestUri = next;
            request.Headers.Remove("Cookie");
            if (cookies.GetCookieHeader(next) is { Length: > 0 } cookie) request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
    }

    private static Uri? Next(HttpResponseMessage response, Uri at)
    {
        if ((int)response.StatusCode is not (300 or 301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } said) return null;
        var next = said.IsAbsoluteUri ? said : new Uri(at, said);
        return next.Scheme is not ("http" or "https") || (at.Scheme == "https" && next.Scheme == "http") ? null : next;
    }

    private static void Keep(CookieContainer cookies, Uri at, HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var given)) return;
        foreach (var one in given)
        {
            try
            {
                cookies.SetCookies(at, one);
            }
            catch (CookieException)
            {
                // One that isn't made as it should be, or is for another site.
            }
        }
    }
}

/// <summary>Traces begun during a home's work say which, as requests do from <see cref="PartGate"/> on.</summary>
internal sealed class SaysTheHomeInTraces : OpenTelemetry.BaseProcessor<Activity>
{
    public override void OnStart(Activity data)
    {
        if (CurrentHome.IdOrNone is { } home) data.SetTag(Telemetry.HomeTag, home.ToString());
    }
}
