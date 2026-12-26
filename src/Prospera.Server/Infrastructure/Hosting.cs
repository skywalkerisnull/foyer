using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

internal static class Hosting
{
    /// <summary>OpenTelemetry over OTLP (ARCH-050), exported only when an endpoint is configured.</summary>
    public static WebApplicationBuilder AddProsperaTelemetry(this WebApplicationBuilder builder)
    {
        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("prospera", serviceVersion: AppVersion.Id))
            .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddNpgsql())
            .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddMeter("System.Runtime"));
        builder.Logging.AddOpenTelemetry(l => { l.IncludeFormattedMessage = true; l.IncludeScopes = true; });
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            otel.UseOtlpExporter();
        }

        return builder;
    }

    /// <summary>Behind a reverse proxy: trust X-Forwarded-* only from the configured proxies.</summary>
    public static IServiceCollection AddProsperaForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            o.AllowedHosts = configuration.GetSection("ForwardedHeaders:AllowedHosts").Get<string[]>() ?? [];
            foreach (var proxy in configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
            {
                o.KnownProxies.Add(IPAddress.Parse(proxy));
            }
        });
        return services;
    }

    public static IServiceCollection AddProsperaDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var dp = services.AddDataProtection().SetApplicationName("prospera");
        if (configuration["DataProtection:KeysPath"] is { Length: > 0 } path)
        {
            dp.PersistKeysToFileSystem(new DirectoryInfo(path));
        }

        return services;
    }

    /// <summary>ARCH-021: migrations are code, applied at boot. Bounded: schema only, no data scans.</summary>
    public static async Task MigrateDatabaseAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        await db.Database.MigrateAsync();
        await HouseholdVersion.WatchEveryTableAsync(db);
    }

    public static NpgsqlDataSource BuildDataSource(IConfiguration configuration)
    {
        var cs = configuration.GetConnectionString("prospera")
            ?? throw new InvalidOperationException("ConnectionStrings:prospera is not configured.");
        // Error detail quotes the row that failed: never into an exception, whatever the connection string says.
        var csb = new NpgsqlConnectionStringBuilder(cs) { IncludeErrorDetail = false };
        // ARCH-025/026: an explicit pool and a client timeout, overridable per environment.
        if (!cs.Contains("Maximum Pool Size", StringComparison.OrdinalIgnoreCase)) csb.MaxPoolSize = 10;
        if (!cs.Contains("Command Timeout", StringComparison.OrdinalIgnoreCase)) csb.CommandTimeout = 15;
        return new NpgsqlDataSourceBuilder(csb.ConnectionString).Build();
    }
}

/// <summary>
/// Readiness reflects the database (ARCH-044). Reports a status only: Prospera is internet-facing. Anyone may ask, so one answer
/// serves everyone for a few seconds.
/// </summary>
internal sealed class DatabaseHealthCheck(IServiceScopeFactory scopes, TimeProvider clock) : IHealthCheck
{
    private readonly HeldAnswer<bool> canConnect = new(async () =>
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.CanConnectAsync();
    }, TimeSpan.FromSeconds(5), clock);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        await canConnect.GetAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
}

/// <summary>
/// Asks once for everyone who wants to know at the same time, and holds the answer for a while. Nobody's giving up ends the asking
/// for the others.
/// </summary>
internal sealed class HeldAnswer<T>(Func<Task<T>> ask, TimeSpan heldFor, TimeProvider clock)
{
    private readonly Lock gate = new();
    private Task<T>? answer;
    private long askedAt;

    public Task<T> GetAsync(CancellationToken ct)
    {
        lock (gate)
        {
            if (answer is null || (answer.IsCompleted && clock.GetElapsedTime(askedAt) >= heldFor))
            {
                askedAt = clock.GetTimestamp();
                answer = Task.Run(ask, CancellationToken.None);
            }

            return answer.WaitAsync(ct);
        }
    }
}
