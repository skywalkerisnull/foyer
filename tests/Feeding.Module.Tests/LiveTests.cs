using System.Net;
using System.Reflection;
using Feeding.Module.Api;

namespace Feeding.Module.Tests;

/// <summary>The hub says that something changed, and nothing else.</summary>
public class LiveTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_hub_takes_no_messages() =>
        Assert.DoesNotContain(typeof(FeedingHub).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly), m => m.GetBaseDefinition().DeclaringType == typeof(FeedingHub));

    [Fact]
    public async Task Only_those_who_may_open_feeding_can_listen()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        const string at = "/feeding/hubs/live/negotiate?negotiateVersion=1";
        Assert.Equal(HttpStatusCode.OK, (await (await app.SignInAsync("sam")).PostAsync(at, null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await app.SignInAsync("child-robin")).PostAsync(at, null, Ct)).StatusCode);
        // Told no, and not sent to sign in: it's a page's script that asks.
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewBrowser().PostAsync(at, null, Ct)).StatusCode);
        // An app's token does as well as a page's session.
        using var api = await app.ApiAsync();
        Assert.Equal(HttpStatusCode.OK, (await api.PostAsync(at, null, Ct)).StatusCode);
    }
}
