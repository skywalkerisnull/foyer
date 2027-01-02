using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What the gate does with somebody whose sign-in isn't known, and who counts as an adult.</summary>
public class WhoGateTests
{
    private static DefaultHttpContext Request(string method, string path, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new("sub", "s1"), new(Roles.ClaimType, Roles.Adult)], "test")) };
        (context.Request.Method, context.Request.Path, context.Request.Host, context.Request.Scheme) = (method, path, new("foyer.example"), "https");
        foreach (var (name, value) in headers) context.Request.Headers[name] = value;
        return context;
    }

    /// <summary>js/offline.js takes any answer below 500 for a change that's been dealt with, in every version of it there has been.</summary>
    [Fact]
    public async Task A_change_from_a_phones_queue_is_refused_so_the_phone_keeps_it()
    {
        var context = Request("POST", "/alpha/notes/add", (SentChanges.Header, Guid.NewGuid().ToString()));
        await WhoGate.RefuseAsync(context);
        Assert.Equal(503, context.Response.StatusCode);
        Assert.Equal("", context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task A_page_goes_to_the_question_and_comes_back()
    {
        var context = Request("GET", "/alpha/plan");
        await WhoGate.RefuseAsync(context);
        Assert.Equal((302, "/who?to=%2Falpha%2Fplan"), (context.Response.StatusCode, context.Response.Headers.Location.ToString()));
    }

    /// <summary>With the database away nobody knows who this is, so nothing opens on a guess. Failing, it's the page that says something's wrong.</summary>
    [Fact]
    public async Task When_the_database_doesnt_answer_nobody_gets_through()
    {
        await using var nowhere = new ServiceCollection().AddDbContext<HomeDbContext>(o => o.UseNpgsql("Host=127.0.0.1;Port=1;Timeout=1")).BuildServiceProvider();
        var modules = new ModuleSet([new StandIns.Alpha()], new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Modules"] = "foyer,alpha" }).Build());
        var through = false;
        var gate = new WhoGate(_ => { through = true; return Task.CompletedTask; }, new PartsStore(nowhere.GetRequiredService<IServiceScopeFactory>(), modules, new Assets(modules), new Foyer.Tests.Chosen(), new HomeMemory(1 << 20), new Presence(new Foyer.Tests.Chosen(), TimeProvider.System), TimeProvider.System));
        await Assert.ThrowsAsync<PartsUnknownException>(() => gate.InvokeAsync(Request("GET", "/people"), null!));
        Assert.False(through);
    }

    /// <summary>One place decides: whatever is for adults is for confirmed ones.</summary>
    [Fact]
    public async Task What_is_for_adults_is_for_confirmed_adults()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFoyerAuth(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Authority"] = "https://login.example.com/v2.0" }).Build(), []);
        await using var built = services.BuildServiceProvider();
        var policy = await built.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(Policies.Adult);
        Assert.Contains(policy!.Requirements, r => r is ConfirmedAdult);
        Assert.Contains(services, s => s.ServiceType == typeof(IAuthorizationHandler) && s.ImplementationType == typeof(ConfirmedAdultHandler));
    }

    [Theory]
    // One's own, for a new person: an adult always, a child only while nobody has confirmed them.
    [InlineData(true, false, true, false, false, true)]
    [InlineData(true, false, false, true, false, true)]
    [InlineData(true, false, false, false, false, false)]
    // Someone new already has no place to give up, or they'd leave a new person behind each time.
    [InlineData(true, false, true, true, true, false)]
    [InlineData(true, false, false, true, true, false)]
    // Anything else is for adults who may speak for others.
    [InlineData(true, true, true, false, false, false)]
    [InlineData(false, false, true, true, false, false)]
    public void Giving_up_ones_own_place_needs_nobody(bool own, bool toSomeoneHere, bool adult, bool unconfirmed, bool isNew, bool may) =>
        Assert.Equal(may, SignInRules.MayGiveUp(own, toSomeoneHere, adult, unconfirmed, isNew));

    [Fact]
    public void Someone_who_said_theyre_new_was_added_the_moment_they_were_linked()
    {
        var added = DateTimeOffset.UnixEpoch.AddTicks(1234567);
        // The database keeps fewer decimals.
        Assert.True(SignInRules.IsNew(added, added.AddTicks(-7)));
        Assert.False(SignInRules.IsNew(added, added.AddSeconds(1)));
    }

    [Fact]
    public void A_sign_in_says_the_name_its_known_by_where_it_comes_from()
    {
        SignIn? Read(params (string, string)[] claims) => PeopleRules.Read(new(new ClaimsIdentity([new("sub", "s1"), .. claims.Select(c => new Claim(c.Item1, c.Item2))], "test")));
        Assert.Equal("sam@example.com", Read(("preferred_username", "sam@example.com"))!.Username);
        Assert.Null(Read(("name", "Sam"))!.Username);
    }
}
