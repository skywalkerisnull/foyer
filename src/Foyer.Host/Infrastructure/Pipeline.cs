using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Foyer.Host.Auth;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Foyer.Host.Infrastructure;

internal static class Pipeline
{
    /// <summary>On every answer of ours. js/foyer.js takes one without it (the proxy's 403 away from home) as not being Foyer.</summary>
    public const string Ours = "X-Foyer";

    /// <summary>From every program in it, so any change to one is another build.</summary>
    public static BuildId Build(IEnumerable<Assembly> programs) => new(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|',
        programs.Append(typeof(IModule).Assembly).Select(p => $"{p.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}:{p.ManifestModule.ModuleVersionId}").Distinct().Order(StringComparer.Ordinal)))))[..12]);

    /// <summary>What the front tells a part in another container, so the page it draws says the build that answers the browser.</summary>
    public const string BuildHeader = "X-Foyer-Front";

    public static string BuildOf(HttpContext context, BuildId here) =>
        context.Request.Headers[BuildHeader] is [{ Length: 12 } front] && front.All(char.IsAsciiHexDigitLower) ? front : here.Value;

    public static void AddTelemetry(this WebApplicationBuilder builder, string service)
    {
        var otel = builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService(service))
            .WithTracing(t => t.AddSource(Telemetry.Name).AddAspNetCoreInstrumentation(o => o.Filter = c => !c.Request.Path.StartsWithSegments("/health"))
                // A calendar's address is as good as its password.
                .AddHttpClientInstrumentation(o => o.FilterHttpRequestMessage = r => !r.Options.TryGetValue(Calendar.WebCalendars.Secret, out _)).AddNpgsql())
            .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddMeter("System.Runtime", Telemetry.Name));
        builder.Logging.AddOpenTelemetry(l => { l.IncludeFormattedMessage = true; l.IncludeScopes = true; });
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) otel.UseOtlpExporter();
    }

    /// <summary>
    /// X-Forwarded-* is believed only from the proxies named, by address or by network: Traefik for the front, the front for a
    /// part in its own container.
    /// </summary>
    public static void AddForwardedHeaders(this IServiceCollection services, IConfiguration configuration) => services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        o.AllowedHosts = configuration.GetSection("ForwardedHeaders:AllowedHosts").Get<string[]>() ?? [];
        foreach (var proxy in configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? []) o.KnownProxies.Add(IPAddress.Parse(proxy));
        foreach (var network in configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? []) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    });

    /// <summary>One session for every container: they share these keys (a volume) and this name.</summary>
    public static void AddSessionKeys(this IServiceCollection services, IConfiguration configuration)
    {
        var keys = services.AddDataProtection().SetApplicationName("foyer");
        if (configuration["DataProtection:KeysPath"] is { Length: > 0 } path) keys.PersistKeysToFileSystem(new DirectoryInfo(path));
    }

    /// <summary>Makes the first key, or reads what's there. Called in turn: containers first starting together would each make their own, and refuse each other's sessions.</summary>
    public static Task ShareSessionKeysAsync(this WebApplication app, CancellationToken ct) => ModuleDatabase.InTurnAsync(app.Services, () =>
    {
        app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("first").Protect([1]);
        return Task.CompletedTask;
    }, ct);

    public static NpgsqlDataSource DataSource(IConfiguration configuration)
    {
        var said = configuration.GetConnectionString("foyer") ?? throw new InvalidOperationException("ConnectionStrings:foyer is not configured.");
        return new NpgsqlDataSourceBuilder(ModuleDatabase.Limited(said, 20).ConnectionString).Build();
    }

    /// <summary>
    /// Only our own files, and no inline script or style element. Style attributes are allowed because tile colours and bar widths
    /// are data, and forms may lead to the sign-in provider because browsers apply <c>form-action</c> to redirects after a post.
    /// </summary>
    public static void UseOurHeaders(this WebApplication app, FoyerAuthOptions auth, IEnumerable<string> pictures, BuildId build, bool own)
    {
        var policy = $"default-src 'none'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self'{string.Concat(pictures.Select(p => " https://" + p))}; font-src 'self'; manifest-src 'self'; "
            + $"connect-src 'self'; form-action 'self' {new Uri(auth.Authority).GetLeftPart(UriPartial.Authority)}; base-uri 'none'; frame-ancestors 'none'";
        app.Use((context, next) =>
        {
            // As the answer starts: the error handler clears anything set before it. A part in another container has set its own.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers[Ours] = build.Value;
                var strict = Accounts.StrictPages.PolicyOf(context);
                if (own)
                {
                    // Opened from another page of Foyer's, a strict one is out of that page's reach, as that one says nothing of the kind: both saying "same-origin" would be together. Firefox has no better word for it.
                    if (strict is not null) headers["Cross-Origin-Opener-Policy"] = "same-origin";
                    // And nowhere else is anybody asked for a passkey.
                    else headers["Permissions-Policy"] = "publickey-credentials-get=(), publickey-credentials-create=()";
                }

                // A file somebody gave us has a tighter one, from a part here or in another container.
                if (headers.ContentSecurityPolicy != GivenFile.Policy) headers.ContentSecurityPolicy = strict ?? policy;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "same-origin";
                if (headers.CacheControl.Count == 0) headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next(context);
        });
    }

    /// <summary>The address that failed, for the error page.</summary>
    public const string FailedPath = "foyer.failed.path";
    /// <summary>Where trying again goes.</summary>
    public const string TryAgain = "foyer.failed.again";

    /// <summary>
    /// Addresses starting "/_" are between Foyer's own containers, and there are none but these: the shell's files, and each door, which asks for a proof only a container can make.
    /// Any other isn't there, on the front above all, which is on the internet.
    /// </summary>
    public static bool IsInside(PathString path, bool front) => path.Value is ['/', '_', ..] && !path.StartsWithSegments(Assets.ShellPath)
        && !(front ? path.Equals(Models.ModelsSetup.Ask) || path.Equals(Models.ModelsSetup.State) || path.Equals(Models.ModelsSetup.Show) : path.StartsWithSegments(Parts.PartsAboutPeople.Door.TrimEnd('/')));

    /// <summary>Failures and missing pages are pages in the shell, with nothing of the failure in them. The API and health checks keep bare ones.</summary>
    public static void UseOurErrorPages(this WebApplication app, bool front)
    {
        // No page of ours has such an address, and a browser would read it as another site's.
        app.Use((context, next) =>
        {
            // Nor is what's between containers, but for the doors this one has: said here, before who's asking or any part comes into it.
            if (ComeBack.IsOurs(context.Request.Path.Value is { Length: > 0 } path ? path : "/") && !IsInside(context.Request.Path, front)) return next(context);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
        app.UseExceptionHandler("/error/500", createScopeForErrors: true);
        app.UseStatusCodePagesWithReExecute("/error/{0}", createScopeForStatusCodePages: true);
        app.Use((context, next) =>
        {
            var failed = context.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath;
            if (failed is not null)
            {
                if (ComeBack.IsFragment(failed) || ComeBack.WantsNoPage(context.Request)) return Task.CompletedTask;
                context.Items[FailedPath] = new PathString(failed);
                // The same address again, or the page a form was on.
                var asked = failed + (context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalQueryString ?? context.Request.QueryString.Value);
                context.Items[TryAgain] = HttpMethods.IsGet(context.Request.Method) && ComeBack.IsOurs(asked) ? asked : ComeBack.To(context);
                context.Request.Method = HttpMethods.Get;
            }
            else if ((AuthSetup.IsApiRequest(context.Request) || AuthSetup.IsHubRequest(context.Request) || context.Request.Path.StartsWithSegments("/health") || ComeBack.WantsNoPage(context.Request))
                && context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            return next(context);
        });
    }

    /// <summary>
    /// A form with a file too big to take is answered with a page. Left to itself the server hangs up part way, and a browser still
    /// sending shows nothing at all: so what's sent is read, up to a point, and thrown away. Only from someone signed in.
    /// The same for an assistant's call, which is answered with the bare status.
    /// </summary>
    public static void UseTooBig(this WebApplication app) => app.Use(async (context, next) =>
    {
        var isCall = AuthSetup.IsMcpRequest(context.Request);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false, MaxRequestBodySize: { } most } limit || !(context.Request.ContentLength > most)
            || context.User.Identity?.IsAuthenticated != true || (!isCall && AuthSetup.IsApiRequest(context.Request)) || AuthSetup.IsHubRequest(context.Request))
        {
            try
            {
                await next(context);
            }
            // One that didn't say how long it is. It's nothing of ours that failed, so nothing is logged.
            catch (BadHttpRequestException e) when (isCall && e.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
            {
                context.Response.StatusCode = e.StatusCode;
            }

            return;
        }

        limit.MaxRequestBodySize = null;
        await ReadAwayAsync(context.Request.BodyReader, context.RequestServices.GetRequiredService<ISettings>().Get(ServerSettings.FormTooBig), context.RequestAborted);
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
    });

    /// <summary>Reads to the end, or until there's been enough, and keeps none of it.</summary>
    internal static async Task ReadAwayAsync(System.IO.Pipelines.PipeReader body, long enough, CancellationToken ct)
    {
        var read = 0L;
        while (read < enough && await body.ReadAsync(ct) is var part)
        {
            read += part.Buffer.Length;
            body.AdvanceTo(part.Buffer.End);
            if (part.IsCompleted) break;
        }
    }

    /// <summary>When the API refuses a page's token, sign in again; when it forbids the call, say so.</summary>
    public static void UseApiFailures(this WebApplication app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
            // A form refused for want of its token: the page it was for had begun, and nothing of it was written. No other 400:
            // those say what's wrong themselves.
            if (!context.Response.HasStarted && context.Response.StatusCode == StatusCodes.Status400BadRequest
                && context.Features.Get<Microsoft.AspNetCore.Antiforgery.IAntiforgeryValidationFeature>() is { IsValid: false })
            {
                Refuse(context, StatusCodes.Status400BadRequest);
            }
        }
        catch (ApiUnauthorizedException) when (!context.Response.HasStarted)
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme);
        }
        catch (ApiNotFreshException e) when (!context.Response.HasStarted)
        {
            await AskingAgain.AskAsync(context, e.For);
        }
        catch (ApiForbiddenException) when (!context.Response.HasStarted)
        {
            Refuse(context, StatusCodes.Status403Forbidden);
        }
        catch (ApiNotFoundException) when (!context.Response.HasStarted)
        {
            Refuse(context, StatusCodes.Status404NotFound);
        }
    });

    /// <summary>The page that asked had begun: with its content type left, the answer would be taken for finished and get no error page.</summary>
    private static void Refuse(HttpContext context, int status)
    {
        context.Response.ContentType = null;
        context.Response.StatusCode = status;
    }
}
