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

    /// <summary>One account that's in two homes. What's said in one never touches the other's picture.</summary>
    [Fact]
    public async Task One_shut_out_in_one_home_still_watches_in_the_other()
    {
        var ended = new Ended();
        using var watchers = new CameraWatchers(ended, new Ways(new Chosen(), new HttpContextAccessor()), TimeProvider.System, NullLogger<CameraWatchers>.Instance);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        T In<T>(Guid home, Func<T> what)
        {
            using var _ = CurrentHome.Be(home);
            return what();
        }

        foreach (var home in new[] { a, b })
        {
            In(home, () =>
            {
                watchers.Began($"{home}", "sam", "http://gateway.test/nursery/whep");
                return true;
            });
        }

        In(a, () =>
        {
            watchers.Shut("sam");
            return true;
        });
        await watchers.EndAsync(TimeSpan.FromHours(1), TestContext.Current.CancellationToken);
        Assert.Equal([$"/nursery/whep/{a}"], ended.Asked);
        Assert.True(In(b, () => watchers.Saw($"{b}", "sam", "http://gateway.test/nursery/whep")));
    }

    private sealed class Ended : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Asked { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    /// <summary>The same form's id, sent in two homes, makes a record in each.</summary>
    [Fact]
    public async Task A_record_sent_again_is_the_same_only_in_its_own_home()
    {
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var dedup = new Feeding.Services.SubmissionDedupService(cache);
        var (a, b, form) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var home in new[] { a, b, a })
        {
            using var _ = CurrentHome.Be(home);
            Assert.Equal($"{home}", await dedup.RunIdempotentAsync("dose", form, () => Task.FromResult($"{CurrentHome.Id}")));
        }
    }
}
