using System.Collections.Concurrent;
using Foyer.Host.Home;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Foyer.Tests;

/// <summary>
/// What a test asks of a server's services itself has no request or job to say which home it's for. So it's put in the home that server has, here and nowhere else, each time it reaches for them:
/// by <c>Arrangement.Front</c> and <c>Of</c>, and by <c>Services</c> of FeedingApp, MiseFactory, ProsperaFactory and E2eHost.
/// It holds for the method that reached for them and what it calls. A service handed back by an async helper comes without it.
/// It hides a job or a call that forgets to say its home, so a test about that says <see cref="Nobody"/>.
/// </summary>
internal static class TheirHome
{
    private static readonly ConcurrentDictionary<Guid, bool> Real = [];
    private static readonly AsyncLocal<bool> Left = new();

    /// <summary>No home for the rest of the method, whatever it reaches for: what the product does then, it does by itself.</summary>
    public static IDisposable Nobody()
    {
        Left.Value = true;
        return new Back(CurrentHome.None());
    }

    private sealed class Back(IDisposable home) : IDisposable
    {
        public void Dispose()
        {
            Left.Value = false;
            home.Dispose();
        }
    }

    public static IServiceProvider InTheirHome(this IServiceProvider services)
    {
        if (Left.Value) return services;
        var home = services.GetRequiredService<Homes>().One;
        Real[home] = true;
        // One the test said itself is left alone, such as another than there is. The home of another server it reached for before isn't.
        if (CurrentHome.IdOrNone is not { } now || now == MadeUp || Real.ContainsKey(now)) CurrentHome.Be(home);
        return services;
    }

    /// <summary>InAHomeAttribute's, for tests that start no server.</summary>
    private static readonly Guid MadeUp = Guid.Parse("0199e000-0000-7000-8000-0000000000aa");

    /// <summary>For a WebApplicationFactory's CreateHost, which those made from it with other settings use too.</summary>
    public static IHost ThatSaysItsHome(this IHost host) => new Said(host);

    private sealed class Said(IHost host) : IHost, IAsyncDisposable
    {
        public IServiceProvider Services => host.Services.InTheirHome();
        public Task StartAsync(CancellationToken cancellationToken = default) => host.StartAsync(cancellationToken);
        public Task StopAsync(CancellationToken cancellationToken = default) => host.StopAsync(cancellationToken);
        public void Dispose() => host.Dispose();

        public async ValueTask DisposeAsync()
        {
            if (host is IAsyncDisposable async) await async.DisposeAsync();
            else host.Dispose();
        }
    }
}
