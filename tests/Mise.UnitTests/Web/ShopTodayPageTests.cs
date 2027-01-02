using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Web;
using AngleSharp.Html.Parser;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server;
using Mise.Server.Plans;
using Mise.Server.Web;

namespace Mise.UnitTests.Web;

/// <summary>"Shop today", served as it is without script on a day of our choosing, with the API's answers made up: which days it offers, and which it says are shown.</summary>
public sealed class ShopTodayPageTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private sealed class Clock(string day) : TimeProvider
    {
        // 10 am in Brisbane.
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(day + "T00:00:00Z", CultureInfo.InvariantCulture);
    }

    private sealed class Brisbane : IZones
    {
        public TimeZoneInfo Home { get; } = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    /// <summary>An empty list for the days asked for, seven when it's left to the home.</summary>
    private sealed class Api : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            IMessage answer = request.RequestUri.AbsolutePath == "/mise/v1/people" ? new ListPeopleResponse() : new ShoppingList
            {
                FromDate = query["days.fromDate"],
                UntilDate = query["days.untilDate"] is { Length: > 0 } until ? until : Weeks.ToText(DateOnly.Parse(query["days.fromDate"]!, CultureInfo.InvariantCulture).AddDays(6)),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonFormatter.Default.Format(answer), Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Shell : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<Router>(0);
            builder.AddComponentParameter(1, nameof(Router.AppAssembly), typeof(MiseSettings).Assembly);
            builder.AddComponentParameter(2, nameof(Router.Found), (RenderFragment<RouteData>)(data => b =>
            {
                b.OpenComponent<RouteView>(0);
                b.AddComponentParameter(1, nameof(RouteView.RouteData), data);
                b.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    /// <summary>The days offered, each with the last day it leads to, and those said to be shown.</summary>
    private static async Task<(string[] Offered, string[] Shown)> OpenAsync(string today, string address)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddRazorComponents();
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddSingleton<ISettings>(new Chosen()).AddSingleton(Asking.Weeks()).AddSingleton<IZones>(new Brisbane()).AddSingleton<TimeProvider>(new Clock(today));
        builder.Services.AddSingleton(new MiseApiClient(new HttpClient(new Api()) { BaseAddress = new Uri("http://mise.test/") }));
        await using var app = builder.Build();
        // As Foyer's own gate does.
        app.Use(async (http, next) =>
        {
            using var home = Foyer.CurrentHome.Be(Guid.NewGuid());
            await next(http);
        });
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapRazorComponents<Shell>().AddAdditionalAssemblies(typeof(MiseSettings).Assembly).AllowAnonymous();
        await app.StartAsync(Ct);
        using var browser = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        var page = new HtmlParser().ParseDocument(await browser.GetStringAsync("/mise/shopping/" + address, Ct));
        var days = page.QuerySelectorAll("#shop-days a").ToList();
        return ([.. days.Select(a => $"{a.TextContent} {a.GetAttribute("href")!.Split('_')[1]}")], [.. days.Where(a => a.HasAttribute("aria-current")).Select(a => a.TextContent)]);
    }

    /// <summary>On a Saturday "Until Friday" is seven days, and both were offered and marked. Whichever way it's asked for, it's the one.</summary>
    [Theory]
    [InlineData("today")]
    [InlineData("today?until=2031-03-14")]
    [InlineData("2031-03-08_2031-03-14")]
    [InlineData("2031-03-07_2031-03-14")] // left open since Friday
    public async Task On_a_saturday_seven_days_are_until_friday_once(string address)
    {
        var (offered, shown) = await OpenAsync("2031-03-08", address);

        Assert.Equal(["Until Friday 2031-03-14", "3 days 2031-03-10", "5 days 2031-03-12", "14 days 2031-03-21"], offered);
        Assert.Equal(["Until Friday"], shown);
    }

    [Theory]
    [InlineData("today", "7 days")]
    [InlineData("today?until=2031-03-14", "Until Friday")]
    [InlineData("2031-03-09_2031-03-15", "7 days")]
    [InlineData("2031-03-08_2031-03-14", "Until Friday")] // Saturday's address
    public async Task On_a_sunday_they_are_two_choices(string address, string chosen)
    {
        var (offered, shown) = await OpenAsync("2031-03-09", address);

        Assert.Equal(["Until Friday 2031-03-14", "3 days 2031-03-11", "5 days 2031-03-13", "7 days 2031-03-15", "14 days 2031-03-22"], offered);
        Assert.Equal([chosen], shown);
    }

    /// <summary>Monday's five days and Wednesday's three are the week's too, and a home may start its weeks on any day.</summary>
    [Fact]
    public void No_last_day_is_offered_twice()
    {
        foreach (var starts in Enum.GetValues<DayOfWeek>())
            foreach (var today in Enumerable.Range(8, 7).Select(d => new DateOnly(2031, 3, d)))
            {
                var choices = ShopText.Choices(today, starts);
                Assert.Distinct(choices.Select(c => c.Until));
                Assert.Equal(Weeks.StartOf(today, starts).AddDays(6), choices[0].Until);
            }
    }
}
