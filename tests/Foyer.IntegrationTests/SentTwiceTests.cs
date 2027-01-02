using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>What a phone kept while offline, sent again while it's still being done: its page was left before the answer came (Infrastructure/SentChanges.cs).</summary>
public class SentTwiceTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Refused = "/holds/page?error=No&keep=1", Done = "/holds/page", Before = "done before", NotYet = "not yet";

    /// <summary>Told that it's done, the phone forgets it. One that's then refused was lost, and nobody was told.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_second_is_answered_by_how_the_first_went(bool refused)
    {
        var (part, foyer, browser, id) = await StartAsync();
        await using var _ = foyer;
        var first = SendAsync(browser, id);
        var one = await part.NextAsync();
        var second = SendAsync(browser, id);
        // Long enough for it to have been answered, if it were to be before the first is done.
        await Task.WhenAny(second, Task.Delay(1500, Ct));
        part.Refuses = refused;
        one.SetResult(refused ? Refused : Done);

        Assert.Equal((refused ? Refused : Done, refused ? Refused : Before), (await first, await second));
        Assert.Equal(refused ? 2 : 1, part.Times);
        Assert.Equal(refused ? Refused : Before, await SendAsync(browser, id));
    }

    /// <summary>Still going after a few seconds: the phone keeps it, and hears how it went the next time. Meanwhile whoever does it goes on saying so.</summary>
    [Fact]
    public async Task One_that_takes_long_is_never_called_done_before_it_is()
    {
        var (part, foyer, browser, id) = await StartAsync();
        await using var _ = foyer;
        var first = SendAsync(browser, id);
        var one = await part.NextAsync();
        Assert.Equal(NotYet, await SendAsync(browser, id));
        for (var i = 0; i < 100 && await AskAsync(foyer, "SELECT under_way_at > received_at FROM home.sent_changes") is not true; i++) await Task.Delay(100, Ct);
        Assert.Equal(true, await AskAsync(foyer, "SELECT under_way_at > received_at FROM home.sent_changes"));

        one.SetResult(Done);
        Assert.Equal(Done, await first);
        Assert.Equal((Before, 1), (await SendAsync(browser, id), part.Times));
    }

    /// <summary>Its page was left, which cuts the request off. What was begun is finished all the same: cut off half way, nobody could say whether it was done.</summary>
    [Fact]
    public async Task One_whose_page_was_left_is_finished()
    {
        var (part, foyer, browser, id) = await StartAsync();
        await using var _ = foyer;
        using var leaves = new CancellationTokenSource();
        var first = SendAsync(browser, id, leaves: leaves);
        var one = await part.NextAsync();
        await leaves.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var second = SendAsync(browser, id);
        await Task.Delay(1000, Ct);
        one.SetResult(Done);
        Assert.Equal((Before, 1), (await second, part.Times));
    }

    /// <summary>A container that stops half way says nothing more, and it's done by the next. If it was only slow, how it ends changes nothing for the one that took it over.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_that_stopped_half_way_is_done_by_the_next(bool refused)
    {
        var (part, foyer, browser, id) = await StartAsync();
        await using var _ = foyer;
        var first = SendAsync(browser, id);
        var slow = await part.NextAsync();
        await AskAsync(foyer, "UPDATE home.sent_changes SET under_way_at = now() - interval '31 seconds'");

        var second = SendAsync(browser, id);
        var next = await part.NextAsync();
        slow.SetResult(refused ? Refused : Done);
        Assert.Equal(refused ? Refused : Done, await first);
        // Still the second's, which hasn't ended.
        Assert.Equal(NotYet, await SendAsync(browser, id));
        next.SetResult(Done);
        Assert.Equal((Done, Before, 2), (await second, await SendAsync(browser, id), part.Times));
    }

    /// <summary>Every part's own, in whichever container does the work.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_part_says_not_yet(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["feeding", "mise", "potager", "tablinum"],
            () => [new Feeding.Module.FeedingModule(), new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null);
        using var browser = await foyer.SignInAsync("alex");
        foreach (var path in new[] { "/feeding/log/dose", "/feeding/log/nappy", "/mise/pantry", "/potager/spray/new", "/tablinum/bins/out", "/send" })
        {
            var id = Guid.NewGuid();
            await AskAsync(foyer, $"INSERT INTO home.sent_changes (id, received_at, sent_by, under_way_at) SELECT '{id}', now(), subject, now() FROM home.people WHERE name = 'alex'");
            Assert.Equal((path, NotYet), (path, await SendAsync(browser, id, path)));
            await AskAsync(foyer, $"UPDATE home.sent_changes SET under_way_at = NULL WHERE id = '{id}'");
            Assert.Equal((path, Before), (path, await SendAsync(browser, id, path)));
        }
    }

    private async Task<(Holds Part, Arrangement Foyer, HttpClient Browser, Guid Id)> StartAsync()
    {
        var part = new Holds();
        var foyer = await Arrangement.StartAsync(services, false, ["holds"], () => [part], null);
        return (part, foyer, await foyer.SignInAsync("alex"), Guid.NewGuid());
    }

    private static async Task<object?> AskAsync(Arrangement foyer, string sql)
    {
        await using var owner = ModuleDatabase.AsOwner(foyer.Front.Services);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, owner);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<string> SendAsync(HttpClient browser, Guid id, string path = "/holds/add", CancellationTokenSource? leaves = null)
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent([]), Headers = { { "X-Foyer-Change", id.ToString() } } };
        using var answer = await browser.SendAsync(post, leaves?.Token ?? Ct);
        return answer.StatusCode switch
        {
            HttpStatusCode.NoContent => Before,
            HttpStatusCode.ServiceUnavailable when answer.Headers.Contains("X-Foyer-Not-Yet") && answer.Headers.Contains("X-Foyer") => NotYet,
            var other => answer.Headers.Location?.ToString() ?? other.ToString(),
        };
    }

    /// <summary>One whose form takes as long as the test says. Once the first has been answered, the rest are at once.</summary>
    private sealed class Holds : IModule
    {
        private readonly System.Threading.Channels.Channel<TaskCompletionSource<string>> begun = System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource<string>>();
        private int times;
        public int Times => times;
        /// <summary>Refuses whatever comes after the first, at once.</summary>
        public bool Refuses { get; set; }
        public async Task<TaskCompletionSource<string>> NextAsync() => await begun.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        public ModuleInfo Info { get; } = new("holds", "Holds", "Invented", "holds", "#b9d977", [new("/holds/page", "Holds", "list")], []);
        public Assembly Pages => typeof(StandIns.Alpha).Assembly;
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }

        public void Map(IEndpointRouteBuilder routes) => routes.MapPost("/add", async (HttpContext context) =>
        {
            if (Interlocked.Increment(ref times) > 1 && Refuses) return Results.Redirect(Refused);
            var how = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            begun.Writer.TryWrite(how);
            return Results.Redirect(await how.Task.WaitAsync(context.RequestAborted));
        });
    }
}
