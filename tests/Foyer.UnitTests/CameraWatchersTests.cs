using Foyer.Tests;
using Feeding.Module;
using Feeding.Module.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foyer.UnitTests;

/// <summary>Here rather than with Feeding's own, which all start its database.</summary>
public sealed class CameraWatchersTests
{
    private sealed class NoClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Nobody is watching.");
    }

    /// <summary>A stop was logged as a failure each time Foyer shut down.</summary>
    [Fact]
    public async Task Stopping_isnt_a_failure()
    {
        var ct = TestContext.Current.CancellationToken;
        using var watchers = new CameraWatchers(new NoClients(), new Ways(new Chosen(), new HttpContextAccessor()), TimeProvider.System, NullLogger<CameraWatchers>.Instance);
        await watchers.StartAsync(ct);
        await watchers.StopAsync(ct);
        Assert.Equal(TaskStatus.RanToCompletion, watchers.ExecuteTask!.Status);
    }
}
