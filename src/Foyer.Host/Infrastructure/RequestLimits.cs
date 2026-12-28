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
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// How fast requests may come from outside (ADR-0019, step 7). Someone signed in is counted by themselves wherever they are, since a whole home may share one address; an assistant apart from
/// the person it's for; and only who isn't signed in by address. Each may use a minute's worth at once, as a phone back from being offline does, and gets it back evenly.
/// Each container that faces the outside counts for itself.
/// </summary>
internal sealed partial class RequestLimits(SettingsReader settings, ModuleSet modules, OwnCall own, ModelProof questions, IOptionsMonitor<OpenIdConnectOptions> signIn, TimeProvider clock, ILogger<RequestLimits> log) : IDisposable
{
    private const string Group = "How fast requests may come";
    private static readonly Counter<long> TurnedAway = Telemetry.Meter.CreateCounter<long>("foyer.requests.turned_away", description: "Requests refused for coming too fast.");

    // Each default is several times what a busy home was reckoned to need, and none can be set so low that the pages stop working, or be turned off.
    private static Setting<int> PerMinute(string id, string key, string title, string description, int usual, int least, int most) =>
        Setting.Number(id, key, title, description, usual, least, most) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Risky = true, Group = Group };

    public static Setting<int> Person { get; } = PerMinute("home.rate_requests", "Home:RateRequests", "Requests from one person", "A minute, from all of their devices together. The camera's picture and pages that wait for news aren't counted.", 3000, 600, 12000);
    public static Setting<int> Assistant { get; } = PerMinute("home.rate_assistants", "Home:RateAssistants", "Requests from one assistant", "A minute, for one person. It never uses up the person's own.", 600, 60, 3000);
    public static Setting<int> SignedOut { get; } = PerMinute("home.rate_signed_out", "Home:RateSignedOut", "Requests from one address, signed out", "A minute, from everyone at that address who isn't signed in. A whole home may be one address.", 300, 120, 3000);
    public static Setting<int> SignIn { get; } = PerMinute("home.rate_sign_in", "Home:RateSignIn", "Sign-ins from one address", "A minute, finished or not. A whole home may be one address.", 30, 10, 300);

    public static IReadOnlyList<Setting> All { get; } = [Person, Assistant, SignedOut, SignIn];

    /// <summary>Whose, by which limit, and how many: a limit that's changed counts afresh. Those nobody has used for a while are forgotten.</summary>
    internal readonly record struct Counted(Setting<int> By, string Whose, int Most);

    private readonly PartitionedRateLimiter<Counted> counts = PartitionedRateLimiter.Create<Counted, Counted>(c => RateLimitPartition.GetTokenBucketLimiter(c, Bucket));
    private readonly Lock saying = new();
    private DateTimeOffset said = DateTimeOffset.MinValue;
    private long since;

    private static TokenBucketRateLimiterOptions Bucket(Counted counted)
    {
        var each = (counted.Most + 59) / 60;
        return new() { TokenLimit = counted.Most, TokensPerPeriod = each, ReplenishmentPeriod = TimeSpan.FromSeconds(60.0 * each / counted.Most), QueueLimit = 0 };
    }

    /// <summary>Before who's asking is worked out, as the way back from signing in is answered there.</summary>
    public Counted? BeforeSignIn(HttpContext context) =>
        Again(context) || IsOurOwn(context) || context.Request.Path != signIn.Get(OpenIdConnectDefaults.AuthenticationScheme).CallbackPath ? null : Of(SignIn, Address(context.Connection.RemoteIpAddress));

    public Counted? Now(HttpContext context)
    {
        var (path, user) = (context.Request.Path, context.User);
        // A split part's files; the front's own never come this far.
        if (Again(context) || IsOurOwn(context) || path.Value?.Split('/', 4) is [_, _, "_assets", _]) return null;
        if (PeopleRules.Read(user) is not { } who || !user.IsMember()) return Of(SignedOut, Address(context.Connection.RemoteIpAddress));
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
        TurnedAway.Add(1, new KeyValuePair<string, object?>("limit", counted.By.Id));
        Say(counted.By);
        return lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) && wait > TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1);
    }

    private Counted Of(Setting<int> by, string whose) => new(by, whose, settings.Get(by));

    /// <summary>The same request, drawing the page that says it failed.</summary>
    private static bool Again(HttpContext context) => context.Features.Get<IStatusCodeReExecuteFeature>() is not null || context.Features.Get<IExceptionHandlerPathFeature>() is not null;

    /// <summary>Foyer calling itself, on this machine or from a part's container. Whatever came through a proxy has the address it came from by now.</summary>
    private bool IsOurOwn(HttpContext context) => context.Connection.RemoteIpAddress is { } from && IPAddress.IsLoopback(from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from)
        || own.Is(context.Request.Headers[OwnCall.Header]) || questions.IsOne(context.Request.Headers[ModelProof.Header]);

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
    /// <summary>Goes before signing in is worked out.</summary>
    public static void UseSignInLimit(this WebApplication app) => app.Use(app.Services.GetRequiredService<RequestLimits>(), (l, c) => l.BeforeSignIn(c));

    /// <summary>Goes straight after it.</summary>
    public static void UseRequestLimits(this WebApplication app) => app.Use(app.Services.GetRequiredService<RequestLimits>(), (l, c) => l.Now(c));

    private static void Use(this WebApplication app, RequestLimits limits, Func<RequestLimits, HttpContext, RequestLimits.Counted?> which) => app.Use(async (context, next) =>
    {
        if (which(limits, context) is { } counted && limits.Take(counted) is { } wait) await RefuseAsync(context, wait);
        else await next(context);
    });

    /// <summary>In the fewest words: drawing Foyer's own page would cost more than most of what was refused.</summary>
    private static Task RefuseAsync(HttpContext context, TimeSpan wait)
    {
        const string Title = "Too much at once", Text = "Foyer has been asked for a lot in a short time. Wait a moment, then try again.";
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        // As the API says it of anything else: 8 is RESOURCE_EXHAUSTED.
        if (AuthSetup.IsApiRequest(context.Request)) return context.Response.WriteAsJsonAsync(new { code = 8, message = Text, details = Array.Empty<object>() }, context.RequestAborted);
        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync($"<!DOCTYPE html><html lang=\"en-AU\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{Title}</title></head><body><h1>{Title}</h1><p>{Text}</p></body></html>", context.RequestAborted);
    }
}
