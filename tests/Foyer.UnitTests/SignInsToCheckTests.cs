using System.Net;
using System.Security.Claims;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

/// <summary>What the adults are shown of those who've said who they are.</summary>
public sealed class SignInsToCheckTests
{
    private sealed class NoToken : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => null;
    }

    private sealed class Utc : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.Utc;
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    private static async Task<string> DrawAsync(bool onHome, params Person[] people)
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton(TimeProvider.System).AddSingleton<IZones, Utc>().AddSingleton<AntiforgeryStateProvider, NoToken>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => WebUtility.HtmlDecode((await renderer.RenderComponentAsync<SignInsToCheck>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["People"] = people, ["OnHome"] = onHome }))).ToHtmlString()));
    }

    private static Person Someone(string id, string name, bool isNew) => new() { Id = id, Name = name, SignedInAs = name, SignInUnconfirmed = true, YoursToConfirm = true, SaysNew = isNew };

    [Theory, InlineData(true), InlineData(false)]
    public async Task Someone_new_and_someone_who_was_here_are_both_shown(bool newFirst)
    {
        Person[] two = [Someone("a", "Kim", true), Someone("b", "Sam", false)];
        var page = await DrawAsync(false, newFirst ? two : [two[1], two[0]]);
        Assert.Contains("Yes, Kim is new", page);
        Assert.Contains("href=\"/people/a#sign-in\"", page);
        Assert.Contains("Yes, that's Sam", page);
        Assert.Contains("No, it's someone else", page);
        Assert.Contains("2 people to confirm", await DrawAsync(true, two));
    }

    [Fact]
    public async Task Someone_new_alone_isnt_offered_as_someone_else()
    {
        var page = await DrawAsync(false, Someone("a", "Kim", true));
        Assert.Contains("Is Kim new here?", page);
        Assert.DoesNotContain("someone else", page);
    }
}
