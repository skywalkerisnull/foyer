using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Playwright;

namespace Foyer.Tests;

/// <summary>
/// The browsers of the Playwright image (their system libraries included), on a network of their own: on this machine's, Chromium drops
/// what it is loading (ERR_NETWORK_CHANGED) whenever any container here starts or stops. Whatever they ask for goes through a
/// <see cref="ToThisMachine"/>, so "localhost" means the same thing to them as to the server and the OIDC container's mapped port.
/// Playwright can do that itself (ExposeNetwork), but pages take about twice as long to load.
/// </summary>
public sealed class BrowserServer : IAsyncDisposable
{
    private readonly IContainer container = new ContainerBuilder("mcr.microsoft.com/playwright:v1.66.0-noble")
        .WithCommand("/bin/sh", "-c", "npx -y playwright@1.66.0 run-server --port 3000 --host 0.0.0.0")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Listening on"))
        .Build();

    private ToThisMachine? way;

    public async Task StartAsync()
    {
        await container.StartAsync();
        way = new(container.IpAddress);
    }

    /// <summary>By the container's own address: a published port would let the rest of the network use the browsers.</summary>
    public async Task<IBrowser> ConnectAsync(IBrowserType browser) => TracesAttribute.Keep(await browser.ConnectAsync($"ws://{container.IpAddress}:3000/", new()
    {
        // "<-loopback>": localhost too, which browsers otherwise never ask a proxy for.
        Headers = new Dictionary<string, string> { ["x-playwright-launch-options"] = $$$"""{"proxy":{"server":"socks5://{{{way!.Address}}}","bypass":"<-loopback>"}}""" },
    }));

    public async ValueTask DisposeAsync()
    {
        way?.Dispose();
        await container.DisposeAsync();
        ToThisMachine.NothingOutside();   // the last test's, if it came too late for it
    }
}
