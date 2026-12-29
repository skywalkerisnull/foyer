using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Feeding.Module.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public class CameraTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Say(HttpMethod method, string path, string type = "application/sdp", string body = "v=0 offer") =>
        new(method, path) { Content = new StringContent(body, Encoding.ASCII, new MediaTypeHeaderValue(type)) };

    [Theory, InlineData(false), InlineData(true)]
    public async Task Signalling_goes_to_the_camera_and_comes_back_and_nothing_else_does(bool split)
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, split, "--Camera:Gateway=" + gateway.Address);
        var browser = await app.SignInAsync("sam");
        Assert.Contains("data-camera", await browser.PageAsync("/feeding/camera"));
        using var answer = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.Equal((HttpStatusCode.Created, "v=0 answer", "/feeding/camera/whep/5e55-10"), (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct), answer.Headers.Location!.OriginalString));
        using var trickle = await browser.SendAsync(Say(HttpMethod.Patch, "/feeding/camera/whep/5e55-10", "application/trickle-ice-sdpfrag", "a=x"), Ct);
        using var done = await browser.DeleteAsync("/feeding/camera/whep/5e55-10", Ct);
        // The session stays here.
        Assert.Equal(["POST /nursery/whep application/sdp v=0 offer 0", "PATCH /nursery/whep/5e55-10 application/trickle-ice-sdpfrag a=x 0", "DELETE /nursery/whep/5e55-10   0"], gateway.Asked);

        foreach (var (method, path, body) in new[] { (HttpMethod.Post, "/feeding/camera/whep/../../garden/whep", "x"), (HttpMethod.Delete, "/feeding/camera/whep/a%2f..%2fb", ""), (HttpMethod.Post, "/feeding/camera/whep", new string('x', 70_000)) })
        {
            using var refused = await browser.SendAsync(Say(method, path, body: body), Ct);
            Assert.False(refused.IsSuccessStatusCode, path);
        }

        using var stranger = app.NewBrowser();
        using var out1 = await stranger.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.NotEqual(HttpStatusCode.Created, out1.StatusCode);
        var child = await app.SignInAsync("child-robin");
        using var out2 = await child.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, out2.StatusCode);
        Assert.Equal(3, gateway.Asked.Count);
        gateway.Answer = 404;
        using var off = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.Equal(HttpStatusCode.BadGateway, off.StatusCode);
    }

    [Fact]
    public async Task The_gateway_is_told_who_asks_and_the_page_never_is()
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, "--Camera:Gateway=" + gateway.Address, "--Camera:User=foyer", "--Camera:Password=s3cret:x");
        var browser = await app.SignInAsync("sam");
        using var answer = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        Assert.Equal("Basic " + Convert.ToBase64String("foyer:s3cret:x"u8), gateway.Password);
        Assert.DoesNotContain("s3cret", await browser.PageAsync("/feeding/camera"));
    }

    [Fact]
    public async Task Without_a_camera_or_with_it_unplugged_its_said()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/camera");
        Assert.Contains("No camera has been set up", page);
        Assert.DoesNotContain("data-camera", page);
        using var none = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        await using var gone = await FeedingApp.StartAsync(containers, null, "--Camera:Gateway=http://127.0.0.1:9/nursery/whep");
        var other = await gone.SignInAsync("sam");
        using var down = await other.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct);
        Assert.Equal(HttpStatusCode.BadGateway, down.StatusCode);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Turned_off_nobody_starts_watching_and_whoever_is_stops_at_their_next_word(bool split)
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, split, "--Camera:Gateway=" + gateway.Address);
        var browser = await app.SignInAsync("sam");
        Assert.Contains("/feeding/camera", await browser.PageAsync("/feeding/today"), StringComparison.Ordinal);
        using (var on = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct)) Assert.Equal(HttpStatusCode.Created, on.StatusCode);
        await app.TurnAsync(Switches.Camera, false);
        using (var still = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep/5e55-10/still"), Ct)) Assert.Equal(HttpStatusCode.NotFound, still.StatusCode);
        // Long before a picture nobody speaks for would be.
        await app.Own.GetRequiredService<CameraWatchers>().EndAsync(TimeSpan.FromHours(1), Ct);
        Assert.Contains(gateway.Asked, a => a.StartsWith("DELETE /nursery/whep/5e55-10", StringComparison.Ordinal));
        var asked = gateway.Asked.Count;
        using (var again = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct)) Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(asked, gateway.Asked.Count);
        foreach (var page in (string[])["today", "more", "charts"]) Assert.DoesNotContain("/feeding/camera", await browser.PageAsync("/feeding/" + page), StringComparison.Ordinal);
        Assert.DoesNotContain("/feeding/camera", await browser.PageAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whoever_can_no_longer_say_theyre_watching_stops_seeing_it()
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, "--Camera:Gateway=" + gateway.Address);
        var watchers = app.Services.GetRequiredService<CameraWatchers>();
        var (browser, alex) = (await app.SignInAsync("sam"), await app.SignInAsync("alex"));
        const string still = "/feeding/camera/whep/5e55-10/still";
        async Task<int> EndedAsync(TimeSpan after)
        {
            await watchers.EndAsync(after, Ct);
            return gateway.Asked.Count(a => a.StartsWith("DELETE /nursery/whep/5e55-10", StringComparison.Ordinal));
        }

        using (await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct)) { }
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync(still, null, Ct)).StatusCode);
        // Nobody can keep or end another's.
        Assert.Equal(HttpStatusCode.NotFound, (await alex.PostAsync(still, null, Ct)).StatusCode);
        Assert.False((await alex.DeleteAsync("/feeding/camera/whep/5e55-10", Ct)).IsSuccessStatusCode);
        Assert.Equal(0, await EndedAsync(TimeSpan.FromSeconds(150)));
        // Shut out, they can't say so, and it's ended once.
        await using (var data = Npgsql.NpgsqlDataSource.Create(app.Database))
        await using (var off = data.CreateCommand("UPDATE home.parts SET is_on = false WHERE id = 'feeding'")) await off.ExecuteNonQueryAsync(Ct);
        await Task.Delay(1500, Ct);
        Assert.NotEqual(HttpStatusCode.NoContent, (await browser.PostAsync(still, null, Ct)).StatusCode);
        Assert.Equal(1, await EndedAsync(TimeSpan.Zero));
        Assert.Equal(1, await EndedAsync(TimeSpan.Zero));
    }

    [Fact]
    public async Task Only_pictures_that_may_exist_are_remembered()
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, "--Camera:Gateway=" + gateway.Address);
        var browser = await app.SignInAsync("sam");
        async Task<HttpStatusCode> StillAsync(string session) => (await browser.PostAsync($"/feeding/camera/whep/{session}/still", null, Ct)).StatusCode;
        Assert.Equal(HttpStatusCode.NotFound, await StillAsync("made-up"));
        // One from before Foyer started again looks like this. Nobody watches ten at once.
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.NoContent, await StillAsync(Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.NotFound, await StillAsync(Guid.NewGuid().ToString()));
        // What the gateway has never heard of is forgotten, whichever way it says so.
        gateway.Ending = 400;
        var watchers = app.Services.GetRequiredService<CameraWatchers>();
        await watchers.EndAsync(TimeSpan.Zero, Ct);
        var asked = gateway.Asked.Count;
        await watchers.EndAsync(TimeSpan.Zero, Ct);
        Assert.Equal(asked, gateway.Asked.Count);
    }

    /// <summary>Without its permission there's no camera: not at any address, and nowhere it could be read of.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Whoever_may_not_see_the_camera_isnt_told_of_one(bool split)
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, split, "--Camera:Gateway=" + gateway.Address);
        var (browser, alex) = (await app.SignInAsync("sam"), await app.SignInAsync("alex"));
        // Adults may to begin with, and assistants never.
        Assert.Contains("/feeding/camera", await browser.PageAsync("/feeding/more"));
        Assert.False(new FeedingModule().Info.Permissions!.Single(p => p.Id == "feeding.camera") is { Everyone: true } or { Assistants: true });
        using (var begun = await browser.SendAsync(Say(HttpMethod.Post, "/feeding/camera/whep"), Ct)) Assert.Equal(HttpStatusCode.Created, begun.StatusCode);

        await AccessTests.LeaveAsync(app, browser, "feeding.log", "feeding.medicines", "feeding.food", "feeding.baby", "feeding.lumen");
        var asked = gateway.Asked.Count;
        foreach (var (method, path) in new[] { (HttpMethod.Post, "/whep"), (HttpMethod.Patch, "/whep/5e55-10"), (HttpMethod.Delete, "/whep/5e55-10"), (HttpMethod.Post, "/whep/5e55-10/still") })
        {
            using var refused = await browser.SendAsync(Say(method, "/feeding/camera" + path), Ct);
            Assert.True(refused.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: {refused.StatusCode}");
        }

        Assert.Equal(asked, gateway.Asked.Count);
        using (var page = await browser.GetAsync("/feeding/camera", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
            Assert.DoesNotContain("data-camera", await page.Content.ReadAsStringAsync(Ct));
        }

        foreach (var path in (string[])["/", "/feeding/today", "/feeding/more", "/feeding/charts", "/feeding/timeline"])
        {
            var page = await browser.PageAsync(path);
            Assert.DoesNotContain("href=\"/feeding/camera", page);
            Assert.DoesNotContain("camera", Browsing.Words(page), StringComparison.OrdinalIgnoreCase);
        }

        // The rest of the room is still theirs, and the camera still everyone else's.
        Assert.Contains("data-camera", await alex.PageAsync("/feeding/camera"));
        if (split) return;
        // The picture they had is ended the next time anybody looks, and not only once it's been quiet.
        await app.Services.GetRequiredService<CameraWatchers>().EndAsync(TimeSpan.FromSeconds(150), Ct);
        Assert.Equal(1, gateway.Asked.Count(a => a.StartsWith("DELETE /nursery/whep/5e55-10", StringComparison.Ordinal)));
    }
}
