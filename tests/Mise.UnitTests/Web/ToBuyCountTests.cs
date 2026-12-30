using System.Net;
using System.Text;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Partials;
using Mise.UnitTests.Ui;

namespace Mise.UnitTests.Web;

/// <summary>However it's asked, there's one number to buy: the shopping page's.</summary>
public class ToBuyCountTests
{
    private static readonly ShoppingList List = new()
    {
        WeekStart = "2026-12-19",
        Items =
        {
            new ShoppingItem { Key = "beef", Name = "beef" },
            new ShoppingItem { Key = "rice", Name = "rice", Checked = true },
            // Under "Check you have these", and not on the list until somebody answers.
            new ShoppingItem { Key = "salt", Name = "salt", Check = ShoppingItemCheck.Staple },
            new ShoppingItem { Key = "oil", Name = "oil", Check = ShoppingItemCheck.Staple },
            new ShoppingItem { Key = "flour", Name = "flour", Check = ShoppingItemCheck.Staple, Answered = true },
        },
    };

    private sealed class Answers : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath.Contains("shopping", StringComparison.OrdinalIgnoreCase) ? JsonFormatter.Default.Format(List)
                : request.RequestUri.AbsolutePath.Contains("weeks/", StringComparison.Ordinal) ? """{ "weekStart": "2026-12-19" }""" : "{}", Encoding.UTF8, "application/json"),
        });
    }

    private static MiseApiClient Api() => new(new HttpClient(new Answers()) { BaseAddress = new Uri("http://mise.test/") });

    [Fact]
    public async Task The_page_calls_two_to_buy()
    {
        var page = await UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?> { ["WeekStart"] = "2026-12-19", ["Items"] = List.Items.ToList() });
        Assert.Equal("(2)", page.QuerySelector("#shopping-to-buy .t-num")!.TextContent);
    }

    [Fact]
    public async Task The_plans_button_says_the_same()
    {
        var plan = await PlanLoader.LoadAsync(Api(), "2026-12-19", new DateOnly(2026, 12, 19), new PlanMay(false, false), PlanWays.Usual, null, TestContext.Current.CancellationToken);
        Assert.Equal(2, plan.ToBuy);
    }

    [Fact]
    public async Task The_tabs_badge_says_the_same()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(Api()).AddSingleton(TimeProvider.System).AddSingleton<IZones>(new Home());
        await using var app = builder.Build();
        app.MapShellParts();
        var badge = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Single(e => e.RoutePattern.RawText == "/_parts/to-buy");
        using var body = new MemoryStream();
        var http = new DefaultHttpContext { RequestServices = app.Services };
        http.Response.Body = body;
        await badge.RequestDelegate!(http);
        Assert.StartsWith("<b>2<", Encoding.UTF8.GetString(body.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void A_dish_doesnt_count_what_is_still_asked_about()
    {
        ShoppingItem[] items = [new() { Name = "beef", EntryIds = { "m1" } }, new() { Name = "salt", EntryIds = { "m1" }, Check = ShoppingItemCheck.Staple }];
        Assert.Equal("1 to buy", ShoppingMealText.ToBuy(["m1"], items));
    }

    private sealed class Home : IZones
    {
        TimeZoneInfo IZones.Home => TimeZoneInfo.Utc;
        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
    }
}
