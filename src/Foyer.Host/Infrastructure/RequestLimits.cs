using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Foyer.Host.Auth;
using Foyer.Host.Home;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// How fast requests may come from outside (ADR-0019, step 7). Someone signed in is counted by themselves wherever they are, since a whole home may share one address; an assistant apart from
/// the person it's for; and only who isn't signed in by address. Each may use a minute's worth at once, as a phone back from being offline does, and gets it back evenly.
/// Each container that faces the outside counts for itself.
/// </summary>
/// <param name="givesBack">False in a test that counts, however slowly it runs: the limiters keep time by themselves and take no clock.</param>
internal sealed partial class RequestLimits(ISettings settings, ModuleSet modules, OwnCall own, ModelProof questions, IOptionsMonitor<OpenIdConnectOptions> signIn, TimeProvider clock, ILogger<RequestLimits> log, bool givesBack = true) : IDisposable
{
    private const string Group = "How fast requests may come";
    private static readonly Counter<long> TurnedAway = Telemetry.Meter.CreateCounter<long>("foyer.requests.turned_away", description: "Requests refused for coming too fast.");

    // Each default is several times what a busy home was reckoned to need, and none can be set so low that the pages stop working, or be turned off.
    private static Setting<int> PerMinute(string id, string key, string title, string description, int usual, int least, int most) =>
        Setting.Number(id, key, title, description, usual, least, most) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Risky = true, Measure = "a minute", Group = Group };

    public static Setting<int> Person { get; } = PerMinute("home.rate_requests", "Home:RateRequests", "Requests from one person", "A minute, from all of their devices together. The camera's picture and pages that wait for news aren't counted.", 3000, 600, 12000);
    public static Setting<int> Assistant { get; } = PerMinute("home.rate_assistants", "Home:RateAssistants", "Requests from one assistant", "A minute, for one person. It never uses up the person's own.", 600, 60, 3000);
    public static Setting<int> SignedOut { get; } = PerMinute("home.rate_signed_out", "Home:RateSignedOut", "Requests from one address, signed out", "A minute, from everyone at that address who isn't signed in. A whole home may be one address.", 300, 120, 3000);
    public static Setting<int> SignIn { get; } = PerMinute("home.rate_sign_in", "Home:RateSignIn", "Sign-ins from one address", "A minute, finished or not. A whole home may be one address.", 30, 10, 300);

    /// <summary>Everyone in a home together, assistants too, so that one can't take the time of every other here. Off for a home that runs alone: each of them has their own limit already.</summary>
    public static Setting<int> Home { get; } = PerMinute("home.rate_home", "Home:RateHome", "Requests from one home", "A minute, from everyone signed in there, over and above each one's own. At 0 they aren't counted together.", 0, 0, 60_000) with { NoneIsOff = true, Group = HomeLimits.Group };
    public static Setting<int> AtOnce { get; } = Setting.Number("home.requests_at_once", "Home:RequestsAtOnce", "Requests from one home at the same time", "Answered side by side, in each container. More are asked to come back in a second. At 0 they aren't counted.", 0, 0, 1000)
        with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Risky = true, Measure = "at once", Group = HomeLimits.Group, NoneIsOff = true };

    public static IReadOnlyList<Setting> All { get; } = [Person, Assistant, SignedOut, SignIn];

    /// <summary>Whose, by which limit, and how many: a limit that's changed counts afresh. Those nobody has used for a while are forgotten.</summary>
    internal readonly record struct Counted(Setting<int> By, string Whose, int Most);

    private readonly PartitionedRateLimiter<Counted> counts = PartitionedRateLimiter.Create<Counted, Counted>(c => RateLimitPartition.GetTokenBucketLimiter(c, c => Bucket(c, givesBack)));
    private readonly Lock saying = new();
    private DateTimeOffset said = DateTimeOffset.MinValue;
    private long since;

    /// <summary>How many of each home's are being answered. One that's had none is as good as not there, and there are no more than there are homes.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> going = new();

    private static TokenBucketRateLimiterOptions Bucket(Counted counted, bool givesBack)
    {
        var each = (counted.Most + 59) / 60;
        return new() { TokenLimit = counted.Most, TokensPerPeriod = each, ReplenishmentPeriod = givesBack ? TimeSpan.FromSeconds(60.0 * each / counted.Most) : TimeSpan.FromDays(1), QueueLimit = 0 };
    }

    /// <summary>Whether it's the way back from signing in.</summary>
    private bool IsWayBack(HttpContext context) => !Again(context) && context.Request.Path == signIn.Get(OpenIdConnectDefaults.AuthenticationScheme).CallbackPath;

    /// <summary>
    /// The way back from no sign-in begun in this browser, or asked for as something other than a page. It can't be finished, so it's turned away for nothing and isn't counted: any other site's page,
    /// open in the home, could ask for as many as it likes and keep everyone there from signing in.
    /// </summary>
    public bool IsNoWayBack(HttpContext context)
    {
        if (!IsWayBack(context)) return false;
        var begun = signIn.Get(OpenIdConnectDefaults.AuthenticationScheme).CorrelationCookie.Name;
        return !IsPage(context.Request) || string.IsNullOrEmpty(begun) || !context.Request.Cookies.Keys.Any(k => k.StartsWith(begun, StringComparison.Ordinal));
    }

    /// <summary>Before who's asking is worked out, as the way back from signing in is answered there.</summary>
    public Counted? BeforeSignIn(HttpContext context) => !IsWayBack(context) || IsOurOwn(context) ? null : Of(SignIn, Address(context.Connection.RemoteIpAddress));

    /// <summary>
    /// Asked for by a browser to show by itself. It says so, and no page can have it say otherwise of a picture, a script or a frame. Passed on by js/sw.js it says only that somebody went there, or
    /// that it's asked for from Foyer itself, which no other site's page can say either. In doubt it's taken for a page: a sign-in refused here can't be finished at all.
    /// One too old to say is taken at what it accepts, and what accepts nothing in particular is no browser.
    /// </summary>
    internal static bool IsPage(HttpRequest request)
    {
        var (what, how, accepts) = (request.Headers["Sec-Fetch-Dest"].ToString(), request.Headers["Sec-Fetch-Mode"].ToString(), request.Headers.Accept.ToString());
        if (request.Headers.ContainsKey("HX-Request")) return false;
        if (what.Length > 0) return what == "document" || (what == "empty" && how is "navigate" or "same-origin" or "");
        return accepts.Length == 0 || accepts.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A page asked for by someone signed out, where the address has none left. It still gets the way in, or whatever else asks from a home, or for pictures on another site's page, would lock everyone there out.
    /// </summary>
    public static bool MaySignIn(HttpContext context) => HttpMethods.IsGet(context.Request.Method) && context.User.Identity?.IsAuthenticated != true && IsPage(context.Request)
        && !AuthSetup.IsApiRequest(context.Request) && !AuthSetup.IsHubRequest(context.Request) && !context.Request.Path.StartsWithSegments("/health");

    public Counted? Now(HttpContext context)
    {
        var (path, user) = (context.Request.Path, context.User);
        // The files of a part that runs elsewhere, passed on. The front's own never come this far: one that does isn't there.
        if (Again(context) || IsOurOwn(context) || path.Value?.Split('/', 4) is [_, var part, "_assets", _] && modules.Remote.ContainsKey(part.ToLowerInvariant())) return null;
        if (PeopleRules.Read(user) is not { } who) return Of(SignedOut, Address(context.Connection.RemoteIpAddress));
        // Signed in, with no place here: as few, but by themselves. Sent to sign in again they'd only come back the same.
        if (!user.IsMember()) return Of(SignedOut, "\n" + who.Subject);
        if (user.FindFirst(Roles.AssistantClaim)?.Value is { } assistant) return Of(Assistant, who.Subject + "\n" + assistant);
        // Asking again is what keeps these going, so one turned away would end what somebody is watching.
        if (AuthSetup.IsHubRequest(context.Request) || path.StartsWithSegments("/health") || modules.Known.SelectMany(m => m.Ongoing ?? []).Any(o => path.StartsWithSegments(o))) return null;
        return Of(Person, who.Subject);
    }

    /// <returns>Null when it may go on, or how long to wait.</returns>
    public TimeSpan? Take(Counted counted)
    {
        using var lease = counts.AttemptAcquire(counted);
        if (lease.IsAcquired) return null;
        TurnedAway.Add(1, new("limit", counted.By.Id), Telemetry.Home);
        Say(counted.By);
        return lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) && wait > TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1);
    }

    /// <summary>The same request among its home's, once its own limit has let it on. Only of somebody who belongs there: a stranger could otherwise use up a home's.</summary>
    public Counted? OfHome(Counted its) => its.By != Person && its.By != Assistant || CurrentHome.IdOrNone is not { } home || settings.Get(Home) is not (> 0 and var most) ? null : new(Home, home.ToString("N"), most);

    /// <summary>Takes a place among those of its home that are answered at once. False when there's none; <paramref name="done"/> gives it back, and is null when they aren't counted.</summary>
    public bool Enter(Counted its, out Action? done)
    {
        done = null;
        if (its.By != Person && its.By != Assistant || CurrentHome.IdOrNone is not { } home || settings.Get(AtOnce) is not (> 0 and var most)) return true;
        if (going.AddOrUpdate(home, 1, (_, n) => n + 1) <= most)
        {
            done = () => going.AddOrUpdate(home, 0, (_, n) => n - 1);
            return true;
        }

        going.AddOrUpdate(home, 0, (_, n) => n - 1);
        TurnedAway.Add(1, new("limit", AtOnce.Id), Telemetry.Home);
        Say(AtOnce);
        return false;
    }

    private Counted Of(Setting<int> by, string whose) => new(by, whose, settings.Get(by));

    /// <summary>The same request, drawing the page that says it failed.</summary>
    private static bool Again(HttpContext context) => context.Features.Get<IStatusCodeReExecuteFeature>() is not null || context.Features.Get<IExceptionHandlerPathFeature>() is not null;

    /// <summary>Foyer calling itself, on this machine or from a part's container. Whatever came through a proxy has the address it came from by now.</summary>
    private bool IsOurOwn(HttpContext context) => context.Connection.RemoteIpAddress is { } from && IPAddress.IsLoopback(from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from)
        || own.Home(context.Request.Headers[OwnCall.Header]) is not null || questions.IsOne(context.Request.Headers[ModelProof.Header]);

    /// <summary>One home has a whole /64 of the newer kind of address, and could use any in it.</summary>
    internal static string Address(IPAddress? from)
    {
        if (from is null) return "";
        if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
        return from.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexStringLower(from.GetAddressBytes().AsSpan(0, 8)) : from.ToString();
    }

    /// <summary>Once a minute at most, or a flood of requests would be one of log lines. Never who, or from where.</summary>
    private void Say(Setting<int> by)
    {
        long n;
        lock (saying)
        {
            since++;
            if (clock.GetUtcNow() - said < TimeSpan.FromMinutes(1)) return;
            (said, n, since) = (clock.GetUtcNow(), since, 0);
        }

        TooFast(log, n, by.Id);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} requests turned away for coming too fast since this was last said, the latest by {Limit}")]
    private static partial void TooFast(ILogger log, long count, string limit);

    public void Dispose() => counts.Dispose();
}

internal static class RequestLimitsPipeline
{
    /// <summary>On the answer to what was turned away: which kind of request it was. A form's own is "POST"; "GET" is the page after it, when what was sent has been done (js/offline.js). <see cref="MayChange.Looking"/> when the home may change nothing.</summary>
    public const string Refused = "X-Foyer-Refused";

    /// <summary>Goes before signing in is worked out.</summary>
    public static void UseSignInLimit(this WebApplication app)
    {
        var limits = app.Services.GetRequiredService<RequestLimits>();
        app.Use(async (context, next) =>
        {
            if (limits.IsNoWayBack(context))
            {
                if (RequestLimits.IsPage(context.Request)) AuthSetup.Unfinished(context);
                else
                {
                    // As few words as it was asked with: the page that says something failed isn't counted either.
                    if (context.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                }
            }
            else if (limits.BeforeSignIn(context) is { } counted && limits.Take(counted) is { } wait) await RefuseAsync(context, wait);
            else await next(context);
        });
    }

    /// <summary>Goes straight after it.</summary>
    public static void UseRequestLimits(this WebApplication app)
    {
        var limits = app.Services.GetRequiredService<RequestLimits>();
        app.Use(async (context, next) =>
        {
            if (limits.Now(context) is not { } counted) await next(context);
            else if ((limits.Take(counted) ?? (limits.OfHome(counted) is { } home ? limits.Take(home) : null)) is not { } wait)
            {
                if (!limits.Enter(counted, out var done)) await RefuseAsync(context, TimeSpan.FromSeconds(1));
                else
                {
                    try
                    {
                        await next(context);
                    }
                    finally
                    {
                        done?.Invoke();
                    }
                }
            }
            else if (!RequestLimits.MaySignIn(context)) await RefuseAsync(context, wait);
            // Where those the provider won't let in are sent. To sign in again they'd come straight back.
            else if (context.Request.Path == "/denied") await next(context);
            else await context.ChallengeAsync();
        });
    }

    /// <summary>In the fewest words: drawing Foyer's own page would cost more than most of what was refused.</summary>
    private static Task RefuseAsync(HttpContext context, TimeSpan wait)
    {
        const string Title = "Too much at once", Text = "Foyer has been asked for a lot in a short time. Wait a moment, then try again.";
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[Refused] = context.Request.Method;
        // As the API says it of anything else: 8 is RESOURCE_EXHAUSTED.
        if (AuthSetup.IsApiRequest(context.Request)) return context.Response.WriteAsJsonAsync(new { code = 8, message = Text, details = Array.Empty<object>() }, context.RequestAborted);
        // An installed app has no button of its own for going back or loading again.
        var isGet = HttpMethods.IsGet(context.Request.Method);
        var (lost, again) = (isGet ? "" : "<p>What you sent wasn't saved.</p>", isGet ? "Try again" : "Go back to the page");
        context.Response.ContentType = "text/html; charset=utf-8";
        // Styles are said on each: nothing is fetched, and the page's rules allow no sheet of its own.
        return context.Response.WriteAsync($"<!DOCTYPE html><html lang=\"en-AU\" style=\"color-scheme:light dark;background:light-dark(#f3f5f4,#0f1211);color:light-dark(#13211b,#eef2f0);font:16px/1.5 system-ui,sans-serif\">"
            + $"<head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{Title}</title></head><body style=\"max-width:32em;margin:0 auto;padding:48px 24px\"><h1 style=\"font-size:28px;line-height:1.2;margin:0 0 12px\">{Title}</h1>{lost}<p>{Text}</p>"
            + "<p style=\"margin-top:24px\"><a style=\"display:inline-block;padding:11px 20px;border-radius:12px;font-weight:600;text-decoration:none;background:light-dark(#13211b,#eef2f0);color:light-dark(#fff,#0f1211)\""
            + $" href=\"{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(ComeBack.To(context))}\">{again}</a></p></body></html>", context.RequestAborted);
    }
}
