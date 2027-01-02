using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Home;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>"Is it still you?" of an assistant from outside (docs/design/accounts.md): it may look at Prospera, which somebody let it do, and nothing else that's asked about.</summary>
public sealed class FreshnessTests
{
    private static Freshness Of(bool own)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton(TimeProvider.System).AddSingleton<OwnCall>().AddHttpContextAccessor();
        services.AddDataProtection();
        return new(new ConfigurationBuilder().AddInMemoryCollection([new("Auth:Own", own ? "true" : "false")]).Build(), services.BuildServiceProvider().GetRequiredService<OwnCall>(), TimeProvider.System);
    }

    [Fact]
    public void An_assistant_may_look_at_the_money_and_do_none_of_the_rest()
    {
        // Whatever its token says of when somebody last showed who they are.
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity([new(Roles.AssistantClaim, "helper"), new("auth_time", $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}")], "test")) };
        var freshness = Of(own: true);
        Assert.Equal([FreshFor.Money], Enum.GetValues<FreshFor>().Where(what => freshness.Is(http, new(what))));
    }

    [Fact]
    public void With_another_provider_nothing_is_asked()
    {
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity([new(Roles.AssistantClaim, "helper")], "test")) };
        var freshness = Of(own: false);
        Assert.All(Enum.GetValues<FreshFor>(), what => Assert.True(freshness.Is(http, new(what))));
    }
}
