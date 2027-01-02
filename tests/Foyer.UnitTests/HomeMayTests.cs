using Foyer.Host.Parts;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What a home may have and do, and which addresses there are for one that may only look (docs/design/homes-apart.md, 12a).</summary>
public sealed class HomeMayTests
{
    [Theory]
    [InlineData(null, false, ""), InlineData("", false, ""), InlineData("only-look", true, ""), InlineData("without:beta without:alpha", false, "alpha beta"), InlineData("only-look without:beta", true, "beta")]
    [InlineData("a-word-from-later without:beta", false, "beta")]
    public void Whats_kept_is_read(string? kept, bool look, string without)
    {
        var may = HomeMay.Read(kept);
        Assert.Equal((look, without), (may.OnlyLook, string.Join(' ', may.Without.Order(StringComparer.Ordinal))));
        Assert.Equal(HomeMay.Read(may.Kept).Kept, may.Kept);
    }

    /// <summary>Whoever adds one has thought about it: nothing of it may change what's recorded. Any other address that isn't a GET is refused.</summary>
    [Fact]
    public async Task These_are_there_for_a_home_that_may_only_look()
    {
        await using var app = OneWayOutTests.Whole();
        var all = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<OnlyReadsAttribute>() is not null).ToList();
        Assert.Equal(
        [
            "foyer.home.v1.AccessService/UpdatePersonAccess", "foyer.home.v1.AssistantsService/RemoveAssistantAccess", "foyer.home.v1.CalendarService/UpdateCalendar", "foyer.home.v1.ConnectionsService/Disconnect",
            "foyer.home.v1.HomeService/Search", "foyer.home.v1.NotificationService/DeletePushDevice", "foyer.home.v1.NotificationService/UpdatePushDevice", "foyer.home.v1.PeopleService/ChoosePerson", "foyer.home.v1.WeatherService/FindTowns",
            "mise.cooking.v1.CookHelpService/PreviewCookQuestion", "mise.cooking.v1.CookingService/GetCookPlan", "mise.recipes.v1.RecipeService/ParseIngredients",
            "prospera.v1.BudgetService/PreviewSharing", "prospera.v1.CategoryService/CountRuleMatches", "prospera.v1.ForecastService/RunForecast", "prospera.v1.ScenarioService/CompareScenarios", "prospera.v1.ScenarioService/TryChanges", "prospera.v1.SearchService/Search",
            "tablinum.bins.v1.BinService/PreviewBins",
        ], all.Select(e => e.Metadata.GetMetadata<GrpcMethodMetadata>()?.Method.FullName.TrimStart('/')).OfType<string>().Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
        [
            "/_models/show", "/_models/state", "/assistants/remove", "/calendar/sharing", "/connections/disconnect", "/mcp", "/moving", "/notifications/devices/{id}/on", "/notifications/devices/{id}/remove", "/people/access",
            "/search", "/signout", "/theme", "/weather/place", "/who",
        ], all.Where(e => e.Metadata.GetMetadata<GrpcMethodMetadata>() is null).Select(e => "/" + e.RoutePattern.RawText!.Trim('/')).Where(p => !p.Contains("/_parts/", StringComparison.Ordinal) && !p.StartsWith("/mise/", StringComparison.Ordinal) && !p.StartsWith("/prospera/", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal));
    }
}
