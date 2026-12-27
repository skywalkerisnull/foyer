using System.Net;
using Foyer.Host.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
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

    public static void AddTelemetry(this WebApplicationBuilder builder, string service)
    {
        var otel = builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService(service))
            .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddNpgsql())
            .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddMeter("System.Runtime"));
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

    public static NpgsqlDataSource DataSource(IConfiguration configuration)
    {
        var said = configuration.GetConnectionString("foyer") ?? throw new InvalidOperationException("ConnectionStrings:foyer is not configured.");
        var c = new NpgsqlConnectionStringBuilder(said);
        // ARCH-025/026: an explicit pool and a client timeout, overridable.
        if (!said.Contains("Maximum Pool Size", StringComparison.OrdinalIgnoreCase)) c.MaxPoolSize = 20;
        if (!said.Contains("Command Timeout", StringComparison.OrdinalIgnoreCase)) c.CommandTimeout = 15;
        return new NpgsqlDataSourceBuilder(c.ConnectionString).Build();
    }

    /// <summary>
    /// Only our own files, and no inline script or style element. Style attributes are allowed because tile colours and bar widths
    /// are data, and forms may lead to the sign-in provider because browsers apply <c>form-action</c> to redirects after a post.
    /// </summary>
    public static void UseOurHeaders(this WebApplication app, FoyerAuthOptions auth)
    {
        var policy = "default-src 'none'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self'; font-src 'self'; manifest-src 'self'; "
            + $"connect-src 'self'; form-action 'self' {new Uri(auth.Authority).GetLeftPart(UriPartial.Authority)}; base-uri 'none'; frame-ancestors 'none'";
        app.Use((context, next) =>
        {
            // As the answer starts: the error handler clears anything set before it. A part in another container has set its own.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers[Ours] = "1";
                headers.ContentSecurityPolicy = policy;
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

    /// <summary>Failures and missing pages are pages in the shell, with nothing of the failure in them. The API and health checks keep bare ones.</summary>
    public static void UseOurErrorPages(this WebApplication app)
    {
        app.UseExceptionHandler("/error/500", createScopeForErrors: true);
        app.UseStatusCodePagesWithReExecute("/error/{0}", createScopeForStatusCodePages: true);
        app.Use((context, next) =>
        {
            var failed = context.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath;
            if (failed is not null)
            {
                context.Items[FailedPath] = new PathString(failed);
                context.Request.Method = HttpMethods.Get;
            }
            else if ((AuthSetup.IsApiRequest(context.Request) || context.Request.Path.StartsWithSegments("/health") || context.Request.Path.Value!.Contains("/_parts/"))
                && context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            return next(context);
        });
    }

    /// <summary>When the API refuses a page's token, sign in again; when it forbids the call, say so.</summary>
    public static void UseApiFailures(this WebApplication app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (ApiUnauthorizedException) when (!context.Response.HasStarted)
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = context.Request.Path + context.Request.QueryString });
        }
        catch (ApiForbiddenException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        }
        catch (ApiNotFoundException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    });
}
