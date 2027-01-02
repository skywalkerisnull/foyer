using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Foyer.Host.Home;
using Foyer.Host.Moving;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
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
            // Between Foyer and its parts only: an app asks HomeService, which gathers them.
            routes.MapGet("/_parts/card", IResult () => module is IHasCard card ? new RazorComponentResult(card.Card) : Results.Content("", "text/html"));
            routes.MapGet("/_parts/attention", async (HttpContext http, IEnumerable<IAttention> all, CancellationToken ct) =>
            {
                if (all.FirstOrDefault(a => a.Module == id) is not { } attention) return [];
                LetRead(http, id, attention, nameof(IAttention.GetAsync));
                return await attention.GetAsync(http.User, ct);
            });
            routes.MapGet("/_parts/dates", async Task<IResult> (DateOnly first, DateOnly last, string[]? without, HttpContext http, IEnumerable<IDates> all, IFeatures features, CancellationToken ct) =>
            {
                if (last < first || last.DayNumber - first.DayNumber >= IDates.MostDays) return Results.BadRequest();
                if (all.FirstOrDefault(d => d.Module == id) is not { } dates) return Results.Ok(Array.Empty<DatedItem>());
                LetRead(http, id, dates, nameof(IDates.GetAsync));
                return Results.Ok((await dates.GetAsync(first, last, http.User, ct)).Where(d => (d.Feature is null || features.On(d.Feature)) && d.Kinds?.Any(k => without?.Contains(k) == true) != true).ToList());
            });
            // An adult's alone, and never an assistant's: none of Foyer's tools asks for it.
            routes.MapGet("/_parts/setup", async (HttpContext http, IEnumerable<ISetup> all, IFeatures features, CancellationToken ct) =>
            {
                if (all.FirstOrDefault(s => s.Module == id) is not { } setup) return [];
                var steps = (await setup.GetAsync(http.User, ct)).Where(s => s.Feature is null || features.On(s.Feature)).ToList();
                // Kept by its id, and its link is pressed from Foyer's own page.
                return steps.FirstOrDefault(s => !SetupRules.IsPartsOwn(s, id)) is null ? steps : throw new InvalidOperationException($"Each of {id}'s setup steps has to have an id and a page that start with the part's.");
            }).RequireAuthorization(Policies.Adult);
            // Beside the switches on "What shows on your calendar", which is a person's own page.
            routes.MapGet("/_parts/dates/chosen", async (HttpContext http, IEnumerable<IDates> all, CancellationToken ct) =>
                http.User.IsAssistant() || all.FirstOrDefault(d => d.Module == id) is not { } dates ? new Dictionary<string, string>() : await dates.ChosenAsync(http.User, ct));
            // The settings page's alone, so an adult's. The names go no further than that.
            routes.MapGet("/_parts/feature-subjects", async (HttpContext http, IEnumerable<IFeatureSubjects> all, CancellationToken ct) =>
            {
                if (all.FirstOrDefault(s => s.Module == id) is not { } of) return Results.NotFound();
                var subjects = await of.GetAsync(http.User, ct);
                return subjects.FirstOrDefault(s => !FeatureSubject.IsId(s.Id)) is null ? Results.Ok(new PartsGateway.Subjects(of.Noun, [.. subjects])) : throw new InvalidOperationException($"One of {id}'s has an id that can't be kept.");
            }).RequireAuthorization(Policies.Adult);
            routes.MapGet("/_parts/settings", async (HttpContext http, IEnumerable<IKeepsSettings> all, CancellationToken ct) =>
                all.FirstOrDefault(s => s.Module == id) is { } keeps ? await keeps.GetAsync(http.User, ct) : []).RequireAuthorization(Policies.Adult);
            routes.MapPost("/_parts/changes", async (ChangeAsked asked, HttpContext http, IEnumerable<ISaysWhatChanges> all, CancellationToken ct) =>
            {
                if (all.FirstOrDefault(s => s.Module == id) is not { } says) return Results.NotFound();
                var of = await says.GetAsync(asked, http.User, ct);
                return of is null or { Says.Length: > 0, Link: null, LinkTitle: null } or { Says.Length: > 0, LinkTitle.Length: > 0 } && (of?.Link is not { } link || link.StartsWith($"/{id}/", StringComparison.Ordinal))
                    ? Results.Ok(new PartsGateway.Said(of)) : throw new InvalidOperationException($"What {id} says of {asked.Setting} has to be a sentence, and a link one of its own pages with words for it.");
            }).RequireAuthorization(Policies.Adult);
            routes.MapPartsMove(id);
            routes.MapPost("/_parts/search", async (PartsGateway.Words asked, HttpContext http, IEnumerable<ISearch> all, CancellationToken ct) =>
            {
                if (all.FirstOrDefault(s => s.Module == id) is not { } search || string.IsNullOrWhiteSpace(asked.Q)) return [];
                LetRead(http, id, search, nameof(ISearch.FindAsync));
                return await search.FindAsync(asked.Q.Trim(), http.User, ct);
            });
        }
    }

    /// <summary>Asked for an assistant, or by Lumen, which was let look here: what answers may call the methods its own <see cref="RpcAttribute"/> names, and no others.</summary>
    private static void LetRead(HttpContext http, string part, object by, string method)
    {
        if ((http.User.IsAssistant() || http.Request.Headers.ContainsKey(AssistantCall.Header)) && http.Request.Headers.Authorization is [{ Length: > 7 } sent])
        {
            http.Items[AssistantCall.Item] = http.RequestServices.GetRequiredService<Assistants.AssistantProof>().Make(sent[7..].Trim(), part, by.GetType().GetMethod(method)?.GetCustomAttribute<RpcAttribute>()?.Names ?? []);
        }
    }

    /// <summary>As long as it's set to be now: the handler's own limit can't be changed once it's in use.</summary>
    internal static async Task InTimeAsync(ISettings settings, Func<CancellationToken, ValueTask> connect, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(settings.Moment(PartSettings.ConnectWait));
        try
        {
            await connect(limit.Token);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The part's container can't be reached in time.", e);
        }
    }

    /// <summary>
    /// The parts in other containers: their requests are passed on as they came. This container has already checked who's asking,
    /// and theirs checks again. An address that doesn't answer comes back as 502 or 504, which the error page explains.
    /// </summary>
    public static void MapPartsElsewhere(this WebApplication app, ModuleSet modules)
    {
        if (modules.Remote.Count == 0) return;
        var settings = app.Services.GetRequiredService<ISettings>();
        var client = new HttpMessageInvoker(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ConnectCallback = async (to, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await InTimeAsync(settings, limit => socket.ConnectAsync(to.DnsEndPoint, limit), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        });
        app.Lifetime.ApplicationStopped.Register(client.Dispose);
        var asItCame = new AsItCame(app.Services.GetRequiredService<BuildId>(), app.Services.GetRequiredService<OwnCall>());
        foreach (var (id, address) in modules.Remote)
        {
            var to = address.GetLeftPart(UriPartial.Authority);
            app.MapForwarder($"/{id}/_assets/{{**rest}}", to, ForwarderRequestConfig.Empty, asItCame, client).AllowAnonymous();
            app.MapPart(id, to, asItCame, client, ForwarderRequestConfig.Empty, new() { ActivityTimeout = LongestChange });
        }
    }

    /// <summary>
    /// How long a part may work on something sent to it without a word. The usual 100 seconds is right for a page, but many files at once can take longer,
    /// and giving up then says that it failed while the part goes on and saves it.
    /// </summary>
    private static readonly TimeSpan LongestChange = TimeSpan.FromMinutes(10);

    internal static void MapPart(this IEndpointRouteBuilder app, string id, string to, HttpTransformer transformer, HttpMessageInvoker client, ForwarderRequestConfig reading, ForwarderRequestConfig sending)
    {
        app.MapForwarder($"/{id}/{{**rest}}", to, reading, transformer, client);
        app.MapForwarder($"/{id}/{{**rest}}", to, sending, transformer, client).WithMetadata(new HttpMethodMetadata([HttpMethods.Post]));
    }
}

/// <summary>
/// The request as the browser sent it, to the address it sent it to. What a proxy in front said about the caller has been taken by now
/// (UseForwardedHeaders), and anything left is a claim nobody checked: it's replaced. Which home it's for goes along the same way.
/// </summary>
internal sealed class AsItCame(BuildId build, OwnCall own) : HttpTransformer
{
    public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage request, string destination, CancellationToken ct)
    {
        await base.TransformRequestAsync(context, request, destination, ct);
        var from = context.Request;
        request.Headers.Host = from.Host.Value;
        if (from.Headers.Cookie.Count > 0)
        {
            request.Headers.Remove("Cookie");
            if (PartsGateway.ForParts(from.Headers.Cookie.ToString()) is { Length: > 0 } cookies) request.Headers.TryAddWithoutValidation("Cookie", cookies);
        }

        foreach (var (name, value) in new[] { ("X-Forwarded-For", context.Connection.RemoteIpAddress?.ToString()), ("X-Forwarded-Proto", from.Scheme), ("X-Forwarded-Host", from.Host.Value), (Infrastructure.Pipeline.BuildHeader, build.Value), (OwnCall.Header, own.Word()),
            (OwnCall.FromOutside, own.Home(from.Headers[OwnCall.Header]) is null ? "1" : null) })
        {
            request.Headers.Remove(name);
            if (!string.IsNullOrEmpty(value)) request.Headers.TryAddWithoutValidation(name, value);
        }
    }
}
