using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>
/// The browsers of the Playwright image (their system libraries included), on a network of their own: on this machine's, Chromium drops
/// what it is loading (ERR_NETWORK_CHANGED) whenever any container here starts or stops. What they ask "localhost" for goes through
/// the test's own connection, so it means the same thing to them as to the server and the OIDC container's mapped port.
/// </summary>
public sealed class BrowserServer : IAsyncDisposable
{
    private readonly IContainer container = new ContainerBuilder("mcr.microsoft.com/playwright:v1.66.0-noble")
        .WithCommand("/bin/sh", "-c", "npx -y playwright@1.66.0 run-server --port 3000 --host 0.0.0.0")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Listening on"))
        .Build();

    public Task StartAsync() => container.StartAsync();

    /// <summary>By the container's own address: a published port would let the rest of the network use the browsers.</summary>
    public async Task<IBrowser> ConnectAsync(IBrowserType browser) =>
        Foyer.Tests.TracesAttribute.Keep(await browser.ConnectAsync($"ws://{container.IpAddress}:3000/", new() { ExposeNetwork = "<loopback>" }));

    public ValueTask DisposeAsync() => container.DisposeAsync();
}
