using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using StackExchange.Redis;

namespace Foyer.Host.Remembering;

/// <summary>Connects to Valkey where there is one, and looks again and again whether it's there and every container can open what's in it. Nothing waits for it.</summary>
internal sealed class ValkeyWatch(ChosenMemory chosen, ValkeyLink link, TimeProvider clock, ILogger<ValkeyWatch> log) : BackgroundService
{
    /// <summary>Well within <see cref="SharedMemory.MarkLasts"/>.</summary>
    internal static readonly TimeSpan Look = TimeSpan.FromMinutes(1), LookAgain = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (chosen.Doubt is { } doubt) log.LogError("Foyer was asked to remember in Valkey and can't, so it remembers in this container's memory alone. {Doubt} docs/getting-started.md says how.", doubt);
        if (chosen.Valkey is null) return;
        await link.ConnectAsync(stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        while (!stoppingToken.IsCancellationRequested)
        {
            await link.Memory!.LookAsync(stoppingToken);
            await Task.Delay(link.Memory.IsInUse ? Look : LookAgain, clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

/// <summary>The one connection to Valkey, begun when it's first looked for.</summary>
internal sealed class ValkeyLink : IDisposable
{
    private readonly Lazy<Task<ConnectionMultiplexer>> connection;
    private readonly RedisCache? cache;

    public ValkeyLink(ChosenMemory chosen, IServiceProvider services)
    {
        // A server that's away doesn't make this fail: it goes on trying by itself.
        connection = new(() => ConnectionMultiplexer.ConnectAsync(chosen.Valkey!));
        if (chosen.Valkey is null) return;
        cache = new(new RedisCacheOptions { InstanceName = "foyer:", ConnectionMultiplexerFactory = async () => await connection.Value });
        Memory = new(cache, () => connection.Value is { IsCompletedSuccessfully: true, Result.IsConnected: true }, services.GetRequiredService<IDataProtectionProvider>, services.GetRequiredService<ILoggerFactory>);
    }

    public SharedMemory? Memory { get; }

    /// <summary>Until it's there, or has had its two seconds: it goes on trying after that.</summary>
    public Task ConnectAsync(CancellationToken ct) => connection.Value.WaitAsync(ct);

    public void Dispose()
    {
        cache?.Dispose();
        if (connection is { IsValueCreated: true, Value.IsCompletedSuccessfully: true }) connection.Value.Result.Dispose();
    }
}

internal static class Remembering
{
    public static void AddHomeMemory(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new ChosenMemory(configuration));
        services.AddSingleton<ValkeyLink>();
        // Asked for late: the settings are remembered by home too.
        services.AddSingleton(sp => new HomeMemory(() => sp.GetRequiredService<ISettings>().Get(ServerSettings.MemoryMost), sp.GetRequiredService<ValkeyLink>().Memory, sp.GetRequiredService<BuildId>().Value, sp.GetRequiredService<ILoggerFactory>));
        services.AddHostedService<ValkeyWatch>();
        services.AddSingleton<MemorySignal>().AddHostedService(sp => sp.GetRequiredService<MemorySignal>());
    }
}
