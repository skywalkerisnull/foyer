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

    private sealed class Answers(ShoppingList list, Func<Exception?>? cooks = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            cooks is not null && request.RequestUri!.AbsolutePath.EndsWith("/cook-sessions", StringComparison.Ordinal)
                ? cooks() is { } wrong ? Task.FromException<HttpResponseMessage>(wrong) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
                : Task.FromResult(Says(request));

        private HttpResponseMessage Says(HttpRequestMessage request) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath.Contains("shopping", StringComparison.OrdinalIgnoreCase) ? JsonFormatter.Default.Format(list)
                : request.RequestUri.AbsolutePath.Contains("weeks/", StringComparison.Ordinal) ? JsonFormatter.Default.Format(PlanSamples.Week()) : "{}", Encoding.UTF8, "application/json"),
        };
    }

    private static MiseApiClient Api(ShoppingList? list = null, Func<Exception?>? cooks = null) => new(new HttpClient(new Answers(list ?? List, cooks)) { BaseAddress = new Uri("http://mise.test/") });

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

    /// <summary>So many to buy, so many still asked about, and one that's done with.</summary>
    private static ShoppingItem[] Items(int buy, int check) =>
    [
        new() { Key = "had", Name = "had", EntryIds = { "m1" }, Checked = true, Check = ShoppingItemCheck.OnHand, Answered = true },
        .. Enumerable.Range(0, buy).Select(i => new ShoppingItem { Key = $"b{i}", Name = $"b{i}", EntryIds = { "m1" } }),
        // What's on hand comes ticked, and is asked about all the same.
        .. Enumerable.Range(0, check).Select(i => new ShoppingItem { Key = $"c{i}", Name = $"c{i}", EntryIds = { "m1" }, Check = i == 0 ? ShoppingItemCheck.OnHand : ShoppingItemCheck.Staple, Checked = i == 0 }),
    ];

    /// <summary>Nothing is "left" while something is still asked about.</summary>
    [Theory]
    [InlineData(0, 0, "Nothing left to buy", null)]
    [InlineData(2, 0, "2 to buy", ", 2 to buy")]
    [InlineData(0, 3, "3 to check", ", 3 to check")]
    [InlineData(2, 3, "2 to buy, 3 to check", ", 2 to buy")]
    public async Task What_is_still_asked_about_isnt_done_with(int buy, int check, string dish, string? button)
    {
        var items = Items(buy, check);
        Assert.Equal(dish, ShoppingMealText.ToBuy(["m1"], items));
        // By meal, a dish with something listed says the same.
        var meal = new ShoppingMeal { Entry = PlanSamples.Entry("m1", "2026-12-19", "Beef curry", MealKind.Recipe), ServingsToBuy = 4 };
        var page = await UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?> { ["WeekStart"] = "2026-12-19", ["Items"] = items, ["Meals"] = new[] { meal }, ["View"] = ShoppingView.Meal });
        Assert.Equal(dish, page.QuerySelector(".shopping-group__count")!.TextContent);

        var plan = await PlanLoader.LoadAsync(Api(new() { WeekStart = "2026-12-19", Items = { items } }), "2026-12-19", new DateOnly(2026, 12, 19), new PlanMay(false, false), PlanWays.Usual, null, TestContext.Current.CancellationToken);
        var board = await UiRenderer.RenderAsync<Mise.Server.Web.Components.Plan.PlanBoard>(new Dictionary<string, object?> { ["Model"] = plan });
        var shopping = board.QuerySelectorAll("a.btn").Single(a => a.TextContent.Contains("Shopping list", StringComparison.Ordinal));
        Assert.Equal(button, shopping.QuerySelector(".count")?.TextContent);
    }

    /// <summary>Who's cooking is a nicety: without it the plan opens, and offers to start.</summary>
    [Theory]
    [InlineData("answers 500")]
    [InlineData("can't be reached")]
    [InlineData("takes too long")]
    public async Task The_plan_opens_when_the_cooks_cant_be_asked_for(string how)
    {
        var api = Api(cooks: () => how switch { "can't be reached" => new HttpRequestException(), "takes too long" => new TaskCanceledException(), _ => null });
        var plan = await PlanLoader.LoadAsync(api, "2026-12-19", new DateOnly(2026, 12, 22), new PlanMay(false, false), PlanWays.Usual, null, TestContext.Current.CancellationToken);
        Assert.Empty(plan.Cooking);
        Assert.Equal(2, plan.ToBuy);
        var page = await UiRenderer.RenderAsync<Mise.Server.Web.Components.Plan.PlanBody>(new Dictionary<string, object?> { ["Model"] = plan });
        Assert.Contains(page.QuerySelectorAll(".tonight a.btn"), a => a.TextContent.Trim() == "Start cooking");
    }

    private sealed class Home : IZones
    {
        TimeZoneInfo IZones.Home => TimeZoneInfo.Utc;
        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
    }
}
