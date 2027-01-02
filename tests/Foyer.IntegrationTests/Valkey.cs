using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Foyer.Tests;

/// <summary>The real one, as deploy/docker-compose.yml has it.</summary>
public sealed class Valkey : IAsyncDisposable
{
    public const string Image = "valkey/valkey:9.2-alpine";

    private readonly IContainer container = new ContainerBuilder(Image).WithPortBinding(6379, true)
        .WithCommand("valkey-server", "--save", "", "--appendonly", "no", "--maxmemory", "64mb", "--maxmemory-policy", "allkeys-lru")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections")).OnTestNetwork().Build();

    public string Address => $"{container.Hostname}:{container.GetMappedPublicPort(6379)}";

    public static async Task<Valkey> StartAsync()
    {
        var valkey = new Valkey();
        await valkey.container.StartAsync();
        return valkey;
    }

    /// <summary>It takes a connection and says nothing: worse for whoever waits than one that's gone.</summary>
    public Task PauseAsync() => container.PauseAsync();
    public Task GoOnAsync() => container.UnpauseAsync();
    public ValueTask DisposeAsync() => container.DisposeAsync();
}
