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
        const string at = "/feeding/hub/negotiate?negotiateVersion=1";
        Assert.Equal(HttpStatusCode.OK, (await (await app.SignInAsync("sam")).PostAsync(at, null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await app.SignInAsync("child-robin")).PostAsync(at, null, Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await app.NewBrowser().PostAsync(at, null, Ct)).StatusCode);
    }
}
