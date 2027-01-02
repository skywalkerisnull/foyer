using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests.Notifications;

/// <summary>Which addresses may be sent to a phone, what they're called, and how many.</summary>
public class PageSentTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/alpha")]
    [InlineData("/alpha/plan?view=week&on=2030-01-05")]
    [InlineData("/alpha/things/3f0c?tab=notes")]
    [InlineData("/calendar?day=2030-01-05")]
    [InlineData("/search?q=code%20of%20conduct")]
    [InlineData("/attention")]
    [InlineData("/alpha/design")]
    public void A_page_with_an_address_of_its_own_can_be_sent(string path) => Assert.Equal(path, PageAddress.Of(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("alpha/plan")]
    [InlineData("https://elsewhere.example/alpha")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//elsewhere.example/alpha")]
    [InlineData("/\\elsewhere.example/alpha")]
    [InlineData("/%2Felsewhere.example")]
    [InlineData("/%5Celsewhere.example")]
    [InlineData("/alpha/..//elsewhere.example")]
    [InlineData("/alpha/../signout")]
    [InlineData("/alpha/%2e%2e/signout")]
    [InlineData("/alpha/%2e%2e%2fsignout")]
    [InlineData("/signin-oidc?code=abc")]
    [InlineData("/SignOut")]
    [InlineData("/v1/people")]
    [InlineData("/alpha/v1/notes")]
    [InlineData("/alpha/hubs/live")]
    [InlineData("/alpha/_parts/card")]
    [InlineData("/alpha/plan/_day")]
    [InlineData("/_foyer/css/foyer.css")]
    [InlineData("/.well-known/oauth-protected-resource")]
    [InlineData("/alpha/papers/list.pdf")]
    [InlineData("/attention/count")]
    [InlineData("/attention/listed")]
    [InlineData("/sw.js")]
    [InlineData("/mcp")]
    [InlineData("/health/live")]
    [InlineData("/denied")]
    [InlineData("/send?page=%2Falpha")]
    [InlineData("/connections?state=abc")]
    [InlineData("/alpha?access_token=abc")]
    [InlineData("/alpha?Token=abc")]
    [InlineData("/alpha?sig=abc")]
    [InlineData("/alpha\n/plan")]
    [InlineData("/alpha plan")]
    public void Anything_else_cant(string? path) => Assert.Null(PageAddress.Of(path));

    [Fact]
    public void What_comes_after_the_hash_isnt_sent_and_one_too_long_isnt_either()
    {
        Assert.Equal("/alpha/plan", PageAddress.Of("/alpha/plan#notes"));
        Assert.NotNull(PageAddress.Of("/alpha?q=" + new string('a', PageAddress.Longest - 9)));
        Assert.Null(PageAddress.Of("/alpha?q=" + new string('a', PageAddress.Longest - 8)));
    }

    /// <summary>Nothing of the page itself: a locked phone is anyone's to read.</summary>
    [Fact]
    public void Its_called_by_its_part_and_no_more()
    {
        var modules = new ModuleSet([new Alpha()], new ConfigurationBuilder().Build());
        Assert.Equal(("A page in Alpha", "A page in Foyer"), (PageAddress.Title("alpha", modules), PageAddress.Title(ModuleSet.Home, modules)));
    }

    /// <summary>An iPhone's notification starts with its part's name, and this one has it already.</summary>
    [Fact]
    public void An_iphone_isnt_told_the_part_twice()
    {
        var alpha = new Alpha().Info;
        Assert.Equal("A page in Alpha", WebPushTransport.Title("https://web.push.apple.com/abc", PageAddress.Title(alpha), alpha));
        Assert.Equal("Alpha · Dinner", WebPushTransport.Title("https://web.push.apple.com/abc", "Dinner", alpha));
    }

    /// <summary>Another's page waits for their quiet hours to be over; it isn't something happening now.</summary>
    [Fact]
    public void Anothers_waits_for_quiet_hours() => Assert.Equal((false, false), (PagesSent.Kind.AnyHour, PagesSent.Kind.Urgent));

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 1, 5, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    [Setting("home.pages_sent")]
    public void Each_person_may_send_so_many_an_hour_and_whoever_runs_foyer_says_how_many()
    {
        var (settings, clock) = (new SettingsReader(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()), null), new Clock());
        var (sent, one, other) = (new PagesSent(settings, clock), Guid.NewGuid(), Guid.NewGuid());
        int Go(Guid who) => Enumerable.Range(0, 300).Count(_ => sent.Take(who));
        Assert.Equal(30, Go(one));
        // One's own are no one else's.
        Assert.Equal(30, Go(other));
        // Nor in another home.
        using (Foyer.CurrentHome.Be(Guid.NewGuid())) Assert.Equal(30, Go(one));
        clock.Now += TimeSpan.FromMinutes(59);
        Assert.Equal(0, Go(one));
        clock.Now += TimeSpan.FromMinutes(1);
        settings.TakeUp(new([new(PagesSent.AnHour.Id, From.Platform, null, "", new("5"))], new Dictionary<string, Guid>(), new(1, default)));
        Assert.Equal(5, Go(one));
    }
}
